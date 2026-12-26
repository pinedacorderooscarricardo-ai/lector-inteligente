using System.Diagnostics;
using System.Threading.Channels;
using Lector.Core.Abstractions;
using Lector.Core.Audio;
using Lector.Shared.Enums;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Core.Speech;

public sealed partial class SpeechPlaybackEngine
{
    private async Task RunPipelineAsync(Channel<PreparedFragment> channel,
        IReadOnlyList<TextSegment> segments, PlaybackSessionHandle session, long generation,
        PlaybackRequest request, CancellationToken ct, int startIndex)
    {
        try
        {
            // La transición a Buffering se publica antes de arrancar productor y
            // consumidor: con un proveedor síncrono (síntesis y salida que completan
            // sin ceder el hilo) el consumidor podía publicar Playing y, justo
            // después, esta línea lo sobrescribía con un Buffering obsoleto.
            if (_states.TryTransition(generation, PlaybackState.Buffering))
                RaiseStatus(PlaybackState.Buffering);

            var producer = ProduceAsync(channel, segments, request, ct, startIndex);
            var consumer = ConsumeAsync(channel, generation, ct);

            // Si una mitad falla o se cancela, la otra debe enterarse: un
            // productor muerto deja al consumidor esperando para siempre y
            // viceversa. Se observa la primera que termina (WhenAny) y solo si
            // terminó mal se cancela la sesión por su handle; si terminó bien
            // no se cancela nada (el productor acaba porque el texto se agotó
            // mientras el consumidor aún drena la cola). Sin tareas de vigía
            // abandonadas: ambas mitades se observan siempre con WhenAll.
            var first = await Task.WhenAny(producer, consumer).ConfigureAwait(false);
            if (first.IsFaulted || first.IsCanceled)
                session.Cancel();

            await Task.WhenAll(producer, consumer).ConfigureAwait(false);

            if (ct.IsCancellationRequested || _states.StateOf(generation) == PlaybackState.Stopping)
            {
                FinishCanceledPipeline(_states, generation,
                    state => RaiseStatus(state, string.Empty));
                Log(DiagnosticLevel.Information, generation, "Lectura cancelada o detenida.");
                return;
            }

            var played = Volatile.Read(ref _played);
            var pending = channel.Reader.Count;
            if (_playbackFailed)
            {
                Fail(generation, "La reproducción terminó con errores de salida.");
            }
            else if (played == Volatile.Read(ref _expectedPlayed) && pending == 0)
            {
                // Completed solo si no queda audio en la cola y se reproducen todos.
                // TryFinish es atómico desde Paused: el puente en dos pasos
                // (Paused→Playing→Completed) perdía el estado terminal si la
                // pausa aterrizaba entre ambas transiciones.
                if (_states.TryFinish(generation, PlaybackState.Completed))
                {
                    RaiseStatus(PlaybackState.Completed, string.Empty);
                    Log(DiagnosticLevel.Information, generation,
                        $"Lectura completada: {played} fragmentos reproducidos.");
                }
            }
            else
            {
                Fail(generation, "La reproducción terminó con fragmentos pendientes.");
            }
        }
        catch (OperationCanceledException)
        {
            await CleanupAbortedSessionAsync().ConfigureAwait(false);
            Log(DiagnosticLevel.Information, generation, "Lectura cancelada: el pipeline terminó por cancelación.");
            if (_states.StateOf(generation) is not (PlaybackState.Stopping or PlaybackState.Stopped))
            {
                // Desde Playing/Paused/Buffering solo se llega a Stopped pasando por
                // Stopping; la máquina de estados lo exige también aquí.
                _states.TryTransition(generation, PlaybackState.Stopping);
                if (_states.TryTransition(generation, PlaybackState.Stopped))
                    RaiseStatus(PlaybackState.Stopped, string.Empty);
            }
        }
        catch (Exception ex)
        {
            await CleanupAbortedSessionAsync().ConfigureAwait(false);
            Fail(generation, UserFacingErrors.Describe(ex), ex);
        }
        finally
        {
            channel.Writer.TryComplete();
            await DrainAsync(channel.Reader).ConfigureAwait(false);

            lock (_sync)
            {
                // Solo se retiran los campos si siguen siendo de ESTA sesión:
                // un finally tardío no puede borrar el worker ni el handle de
                // una lectura nueva que ya hubiera empezado.
                if (ReferenceEquals(_session, session))
                {
                    _session = null;
                    _activeRequest = null;
                    _activeSegments = null;
                    _activeCallerToken = default;
                }
                if (generation == Interlocked.Read(ref _generation))
                    _worker = null;
            }

            // La sesión ya no usará el sintetizador ni el token: se liberan
            // exactamente una vez (handle) incluso si terminó por error. Si
            // StopCoreAsync ya los liberó, estos segundos intentos no hacen nada.
            session.DisposeLifetime();
            session.ReleaseLease();
            _metrics.CompleteSession(_prefetch.Target);
        }
    }

    private async Task ProduceAsync(Channel<PreparedFragment> channel,
        IReadOnlyList<TextSegment> segments, PlaybackRequest request, CancellationToken ct,
        int startIndex)
    {
        var mismatchReported = false;
        try
        {
            for (var i = startIndex; i < segments.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                await _pauseGate.WaitAsync(ct).ConfigureAwait(false);

                // Límite adaptativo: como máximo 'target' fragmentos preparados.
                await _prefetch.WaitForCapacityAsync(() => channel.Reader.Count, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();

                var segment = segments[i];
                var spoken = new SpeechRequest(segment.Text, request.VoiceId, request.Rate,
                    request.Volume, request.Pitch, request.Culture).Validate();

                var clock = Stopwatch.StartNew();
                var audio = await _synthesisRetry.SynthesizeAsync(spoken, i, ct).ConfigureAwait(false);
                clock.Stop();

                if (audio is null)
                {
                    // Sin audio no hay síntesis que medir: registrarla inflaría
                    // SynthesizedFragments y el tiempo medio con reintentos y
                    // esperas que no produjeron nada.
                    _metrics.RecordSkippedSynthesis();
                    continue;
                }

                _prefetch.RecordSynthesis(clock.Elapsed);
                _metrics.RecordSynthesis(clock.Elapsed, _prefetch.Target);

                try
                {
                    // La inspección es solo diagnóstico (métricas): su fallo no
                    // debe descartar un fragmento perfectamente reproducible.
                    bool inspected;
                    WavFormatInfo format;
                    try { inspected = WavFormatInspector.TryRead(audio, out format); }
                    catch (Exception ex)
                    {
                        inspected = false;
                        format = default;
                        if (!mismatchReported)
                        {
                            mismatchReported = true;
                            ReportError(new SpeechError(_engine.Id,
                                $"No se pudo inspeccionar el formato de un fragmento: {UserFacingErrors.Describe(ex)}",
                                true, ex));
                        }
                    }

                    if (inspected &&
                        _metrics.TryAcceptFormat(format))
                    {
                        _metrics.RecordFormatMismatch();
                        if (!mismatchReported)
                        {
                            mismatchReported = true;
                            ReportError(new SpeechError(_engine.Id,
                                "Los fragmentos no comparten el mismo formato WAV; cada uno se reproduce de forma independiente.",
                                true));
                        }
                    }

                    await channel.Writer.WriteAsync(new PreparedFragment(segment, audio), ct).ConfigureAwait(false);
                }
                catch
                {
                    // Incluye cancelación y cierre del canal: ningún stream
                    // creado puede quedar abandonado, y un fallo al liberarlo
                    // no debe enmascarar la excepción original.
                    await SafeDisposeAsync(audio).ConfigureAwait(false);
                    throw;
                }

                _metrics.RecordPrefetchPeak(channel.Reader.Count);
            }
        }
        finally
        {
            _producerCompleted = true;
            channel.Writer.TryComplete();
        }
    }

    private async Task ConsumeAsync(Channel<PreparedFragment> channel, long generation, CancellationToken ct)
    {
        DateTimeOffset? previousEnd = null;
        var first = true;

        try
        {
            while (await channel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                await _pauseGate.WaitAsync(ct).ConfigureAwait(false);

                if (channel.Reader.Count == 0 && !_producerCompleted &&
                    _states.StateOf(generation) == PlaybackState.Playing &&
                    _states.TryTransition(generation, PlaybackState.Buffering))
                {
                    RaiseStatus(PlaybackState.Buffering);
                }

                while (channel.Reader.TryRead(out var fragment))
                {
                    // Desde que se retira de la cola, el stream es propiedad de este
                    // bucle. El finally externo garantiza su liberación incluso si la
                    // cancelación llega antes de empezar a reproducirlo.
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        await _pauseGate.WaitAsync(ct).ConfigureAwait(false);

                        // Una pausa que cierra la compuerta inmediatamente
                        // después de la espera anterior no debe iniciar el
                        // fragmento: la compuerta es la fuente de verdad (se
                        // cierra antes de publicar Paused y se abre tras
                        // reanudar la salida), así que basta reesperar a ella.
                        while (_pauseGate.IsClosed)
                        {
                            await _pauseGate.WaitAsync(ct).ConfigureAwait(false);
                            ct.ThrowIfCancellationRequested();
                        }

                        _prefetch.OnFragmentConsumed();

                        var now = DateTimeOffset.UtcNow;
                        if (first)
                        {
                            first = false;
                            _metrics.RecordFirstFragment(_metrics.SessionElapsed);
                        }
                        else if (previousEnd is not null)
                        {
                            _metrics.RecordInterFragmentGap(now - previousEnd.Value);
                        }

                        _cursor.MoveTo(fragment.Segment);
                        Log(DiagnosticLevel.Debug, generation,
                            $"Fragmento {fragment.Segment.FragmentIndex + 1} de {_cursor.Take().Total}.");

                        // Una pausa que aterriza entre la espera de la compuerta y
                        // este punto no debe publicar Playing: la comprobación y la
                        // transición son atómicas (antes se leía el estado y se
                        // publicaba a ciegas, invirtiendo la pausa).
                        if (_states.TryMarkPlaying(generation))
                            RaiseStatus(PlaybackState.Playing);

                        var clock = Stopwatch.StartNew();
                        try
                        {
                            await _output.PlayAsync(fragment.Audio, ct).ConfigureAwait(false);
                            // Solo un fragmento reproducido correctamente cuenta como
                            // reproducido; un fallo no debe inflar el progreso ni métricas.
                            Interlocked.Increment(ref _played);
                            _metrics.RecordPlayed();
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            _playbackFailed = true;
                            ReportError(new SpeechError(_engine.Id,
                                $"Error al reproducir el fragmento {fragment.Segment.FragmentIndex + 1}: {UserFacingErrors.Describe(ex)}",
                                true, ex));
                        }
                        finally
                        {
                            clock.Stop();
                            previousEnd = DateTimeOffset.UtcNow;
                            _prefetch.RecordPlayback(clock.Elapsed);

                            _metrics.RecordPlayback(clock.Elapsed, channel.Reader.Count + 1);
                        }
                    }
                    finally
                    {
                        await SafeDisposeAsync(fragment.Audio).ConfigureAwait(false);
                    }
                }

                // Cola vacía y el productor aún no ha terminado: hay una espera
                // real de síntesis. Se publica Buffering aquí (tras drenar la
                // cola), que es donde la condición puede cumplirse; comprobarla
                // tras WaitToReadAsync exigiría Count==0 con un elemento listo.
                if (!_producerCompleted && _states.StateOf(generation) == PlaybackState.Playing &&
                    _states.TryTransition(generation, PlaybackState.Buffering))
                {
                    RaiseStatus(PlaybackState.Buffering);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
    }

    /// <summary>
    /// Libera un búfer sin que su fallo aborte el pipeline: el fragmento ya se
    /// reprodujo (o se descartó por cancelación), así que un dispose que lanza
    /// solo se reporta, nunca sustituye al resultado ni pierde el resto.
    /// </summary>
    private async Task SafeDisposeAsync(Stream audio)
    {
        try { await audio.DisposeAsync().ConfigureAwait(false); }
        catch (Exception ex)
        {
            ReportError(new SpeechError(_engine.Id,
                "No se pudo liberar el búfer de un fragmento.", true, ex));
        }
    }

    /// <summary>Libera los streams pregenerados que no llegaron a reproducirse.</summary>
    private async Task DrainAsync(ChannelReader<PreparedFragment> reader)
    {
        while (reader.TryRead(out var fragment))
        {
            try { await fragment.Audio.DisposeAsync().ConfigureAwait(false); }
            catch (Exception ex)
            {
                // Un stream que no se libera no debe impedir liberar los demás
                // ni la limpieza de la sesión en el finally del pipeline, pero
                // tampoco desaparecer en silencio: se reporta como recuperable.
                ReportError(new SpeechError(_engine.Id,
                    "No se pudo liberar el búfer de un fragmento.", true, ex));
            }
        }
    }
}
