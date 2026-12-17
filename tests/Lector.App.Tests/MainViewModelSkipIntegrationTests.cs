using System.Text;
using Lector.Core.Abstractions;
using Lector.Core.Reading;
using Lector.Core.Speech;
using Lector.Presentation.ViewModels;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.App.Tests;

/// <summary>
/// FASE G: integración de los controles de navegación de la interfaz con el motor.
/// Combina pruebas con el reproductor falso del harness (botones, estados, filtro de
/// generación) y una prueba de extremo a extremo con SpeechPlaybackEngine real y
/// proveedores de voz/audio simulados.
/// </summary>
public class MainViewModelSkipIntegrationTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);
    private static Task HoldUntilCanceled(CancellationToken ct) => Task.Delay(Timeout.Infinite, ct);

    [Fact]
    public void StaleSessionStatus_CannotRegressUiPositionOrState()
    {
        var harness = new Harness();
        var vm = harness.Create();

        harness.Playback.RaiseStatus(new PlaybackStatus(
            PlaybackState.Playing, 2, 4, 0.75, "fragmento actual",
            Position: TimeSpan.FromSeconds(5), Duration: TimeSpan.FromSeconds(10), SessionGeneration: 5));

        Assert.Equal("Reproduciendo — fragmento 3 de 4", vm.Status);
        Assert.Equal(0.75, vm.Progress);
        Assert.Equal("fragmento actual", vm.CurrentText);
        Assert.Equal("0:05", vm.PlaybackPositionText);
        Assert.Equal("0:10", vm.PlaybackDurationText);
        Assert.True(vm.PauseCommand.CanExecute(null));
        Assert.False(vm.ResumeCommand.CanExecute(null));
        Assert.True(vm.SkipForwardCommand.CanExecute(null));
        Assert.True(vm.SkipBackwardCommand.CanExecute(null));

        // Estados de sesiones anteriores (saltos ya superados): la interfaz los ignora.
        harness.Playback.RaiseStatus(new PlaybackStatus(
            PlaybackState.Playing, 0, 4, 0.25, "viejo",
            Position: TimeSpan.FromSeconds(1), Duration: TimeSpan.FromSeconds(10), SessionGeneration: 4));
        harness.Playback.RaiseStatus(new PlaybackStatus(
            PlaybackState.Paused, 1, 4, 0.5, "viejo en pausa", SessionGeneration: 3));
        harness.Playback.RaiseStatus(new PlaybackStatus(
            PlaybackState.Playing, 1, 4, 0.5, "viejo intermedio",
            SessionGeneration: 2));

        Assert.Equal("Reproduciendo — fragmento 3 de 4", vm.Status);
        Assert.Equal(0.75, vm.Progress);
        Assert.Equal("fragmento actual", vm.CurrentText);
        Assert.Equal("0:05", vm.PlaybackPositionText);
        Assert.Equal("0:10", vm.PlaybackDurationText);
        Assert.True(vm.PauseCommand.CanExecute(null));
        Assert.False(vm.ResumeCommand.CanExecute(null));

        // Una transición de la misma sesión sí se acepta.
        harness.Playback.RaiseStatus(new PlaybackStatus(
            PlaybackState.Paused, 2, 4, 0.75, "fragmento actual",
            Position: TimeSpan.FromSeconds(6), Duration: TimeSpan.FromSeconds(10), SessionGeneration: 5));
        Assert.Equal("En pausa — fragmento 3 de 4", vm.Status);
        Assert.Equal(0.75, vm.Progress);
        Assert.Equal("0:06", vm.PlaybackPositionText);
        Assert.True(vm.ResumeCommand.CanExecute(null));
        Assert.True(vm.SkipForwardCommand.CanExecute(null));
        Assert.True(vm.SkipBackwardCommand.CanExecute(null));

        // Una generación mayor (nueva sesión) reemplaza la posición confirmada.
        harness.Playback.RaiseStatus(new PlaybackStatus(
            PlaybackState.Playing, 3, 4, 1.0, "nuevo",
            Position: TimeSpan.FromSeconds(7), Duration: TimeSpan.FromSeconds(10), SessionGeneration: 6));
        Assert.Equal("Reproduciendo — fragmento 4 de 4", vm.Status);
        Assert.Equal(1.0, vm.Progress);
        Assert.Equal("nuevo", vm.CurrentText);
        Assert.Equal("0:07", vm.PlaybackPositionText);

        // Y un estado aún más antiguo que el anterior tampoco retrocede la interfaz.
        harness.Playback.RaiseStatus(new PlaybackStatus(
            PlaybackState.Paused, 0, 4, 0.25, "obsoleto",
            Position: TimeSpan.FromSeconds(8), SessionGeneration: 5));
        Assert.Equal("Reproduciendo — fragmento 4 de 4", vm.Status);
        Assert.Equal(1.0, vm.Progress);
        Assert.Equal("nuevo", vm.CurrentText);
        Assert.Equal("0:07", vm.PlaybackPositionText);
        Assert.True(vm.PauseCommand.CanExecute(null));
        Assert.False(vm.ResumeCommand.CanExecute(null));
    }

    [Fact]
    public async Task SkipButtons_CanExecuteFollowsPlaybackState_AndForwardBackwardReachEngine()
    {
        var harness = new Harness();
        var vm = harness.Create();
        vm.Text = "texto de prueba";

        Assert.False(vm.SkipForwardCommand.CanExecute(null));
        Assert.False(vm.SkipBackwardCommand.CanExecute(null));

        vm.PlayCommand.Execute(null);
        Assert.Equal(PlaybackState.Playing, harness.Playback.State);
        Assert.True(vm.SkipForwardCommand.CanExecute(null));
        Assert.True(vm.SkipBackwardCommand.CanExecute(null));

        vm.SkipForwardCommand.Execute(null);
        await Wait.UntilAsync(() => harness.Playback.SkipDeltas.Count == 1);
        vm.SkipBackwardCommand.Execute(null);
        await Wait.UntilAsync(() => harness.Playback.SkipDeltas.Count == 2);
        Assert.Equal(new[] { 1, -1 }, harness.Playback.SkipDeltas);
        Assert.Equal(PlaybackState.Playing, harness.Playback.State);

        vm.PauseCommand.Execute(null);
        Assert.Equal(PlaybackState.Paused, harness.Playback.State);
        Assert.True(vm.SkipForwardCommand.CanExecute(null));
        Assert.True(vm.SkipBackwardCommand.CanExecute(null));
        Assert.True(vm.ResumeCommand.CanExecute(null));
        Assert.False(vm.PauseCommand.CanExecute(null));

        vm.StopCommand.Execute(null);
        Assert.Equal(PlaybackState.Stopped, harness.Playback.State);
        Assert.False(vm.SkipForwardCommand.CanExecute(null));
        Assert.False(vm.SkipBackwardCommand.CanExecute(null));
    }

    [Fact]
    public async Task ConcurrentSkipCommands_SameButtonCoalesces_OtherButtonStillReachesEngine()
    {
        var harness = new Harness();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Playback.SkipGate = gate;
        harness.Playback.State = PlaybackState.Playing;
        var vm = harness.Create();
        var forwardDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backwardDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.SkipForwardCommand.CanExecuteChanged += (_, _) => forwardDone.TrySetResult();
        vm.SkipBackwardCommand.CanExecuteChanged += (_, _) => backwardDone.TrySetResult();

        vm.SkipForwardCommand.Execute(null);
        // Doble pulsación del mismo botón mientras la primera sigue en vuelo: se ignora.
        vm.SkipForwardCommand.Execute(null);
        // El botón opuesto es otro comando: su solicitud también llega al motor,
        // que en producción las serializa y aplica la última.
        vm.SkipBackwardCommand.Execute(null);

        Assert.Equal(new[] { 1, -1 }, harness.Playback.SkipDeltas);
        Assert.False(forwardDone.Task.IsCompleted);
        Assert.False(backwardDone.Task.IsCompleted);

        gate.TrySetResult();
        await Task.WhenAll(forwardDone.Task, backwardDone.Task).WaitAsync(TestTimeout);
        Assert.Equal(PlaybackState.Playing, harness.Playback.State);

        // Tras completarse las operaciones en vuelo, el botón vuelve a aceptar
        // saltos. El cambio de CanExecute precede al fin interno del comando, así
        // que se reintenta la pulsación hasta que el anti-duplicado la acepte.
        await Wait.UntilAsync(() =>
        {
            vm.SkipForwardCommand.Execute(null);
            return harness.Playback.SkipDeltas.Count == 3;
        });
        Assert.Equal(1, harness.Playback.SkipDeltas[2]);
        Assert.Equal(PlaybackState.Playing, harness.Playback.State);
    }

    [Fact]
    public async Task RealBufferedEngine_UiFollowsConfirmedPosition_AcrossForwardPauseBackwardSkip()
    {
        var engine = new InlineSpeechEngine();
        var bravoGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var alfaGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var output = new InlineGatedOutput
        {
            Position = TimeSpan.FromSeconds(1),
            Duration = TimeSpan.FromSeconds(4),
            Gate = (call, ct) => call switch
            {
                1 => HoldUntilCanceled(ct),
                2 => bravoGate.Task.WaitAsync(ct),
                3 => alfaGate.Task.WaitAsync(ct),
                _ => Task.CompletedTask
            }
        };
        await using var playback = new SpeechPlaybackEngine(engine, output, new InlinePipeSegmenter());
        var harness = new Harness();
        var coordinator = new ReadingCoordinator(harness.TextProcessor, harness.CodeEngine, playback);
        using var vm = new MainViewModel(coordinator, playback, harness.Catalog, harness.Preferences,
            harness.Documents, harness.Profiles,
            dispatch: action => action(), isMainThread: () => true, history: harness.History);
        // El procesador lingüístico conserva los separadores '|' del segmentador
        // de prueba cuando los símbolos se leen en modo literal.
        vm.SymbolsEnabled = false;
        vm.Text = "Alfa|Bravo|Charlie|Delta";

        vm.PlayCommand.Execute(null);
        await Wait.UntilAsync(
            () => vm.CurrentText == "Alfa" && vm.Status == "Reproduciendo — fragmento 1 de 4"
                && output.PlayedSnapshot().Length == 1,
            () => $"Inicio no confirmado: estado UI='{vm.Status}', texto UI='{vm.CurrentText}', " +
                $"motor={playback.State}, llamadas síntesis={engine.SynthCalls}, " +
                $"estado motor='{PlaybackStatusFormatter.Compact(playback.CurrentStatus)}', " +
                $"reproducidos=[{string.Join(", ", output.PlayedSnapshot())}].");
        Assert.Equal(0.25, vm.Progress);
        AssertUiMatchesEngine(vm, playback);
        Assert.True(vm.PauseCommand.CanExecute(null));
        Assert.True(vm.SkipForwardCommand.CanExecute(null));
        Assert.True(vm.SkipBackwardCommand.CanExecute(null));
        Assert.False(vm.ResumeCommand.CanExecute(null));
        Assert.Equal(new[] { "WAV:Alfa" }, output.PlayedSnapshot());

        // Botón de avance: la interfaz solo refleja el estado confirmado por el motor.
        vm.SkipForwardCommand.Execute(null);
        await Wait.UntilAsync(() => vm.CurrentText == "Bravo" && vm.Status == "Reproduciendo — fragmento 2 de 4"
            && output.PlayedSnapshot().Length == 2);
        Assert.Equal(0.5, vm.Progress);
        AssertUiMatchesEngine(vm, playback);
        var engineBravo = playback.CurrentStatus;
        Assert.Equal(1, engineBravo.CurrentFragment);
        Assert.Equal(5, engineBravo.FragmentStartIndex);
        Assert.Equal(5, engineBravo.FragmentLength);
        Assert.True(vm.PauseCommand.CanExecute(null));
        Assert.True(vm.SkipForwardCommand.CanExecute(null));
        Assert.Equal(new[] { "WAV:Alfa", "WAV:Bravo" }, output.PlayedSnapshot());

        // Pausa tras el salto: la posición y el fragmento confirmados no cambian.
        vm.PauseCommand.Execute(null);
        await Wait.UntilAsync(() => vm.Status == "En pausa — fragmento 2 de 4");
        Assert.Equal(0.5, vm.Progress);
        Assert.Equal("Bravo", vm.CurrentText);
        AssertUiMatchesEngine(vm, playback);
        Assert.False(vm.PauseCommand.CanExecute(null));
        Assert.True(vm.ResumeCommand.CanExecute(null));
        Assert.True(vm.SkipForwardCommand.CanExecute(null));
        Assert.True(vm.SkipBackwardCommand.CanExecute(null));

        // Retroceso desde pausa: reinicia en Alfa y vuelve a estado Playing.
        vm.SkipBackwardCommand.Execute(null);
        await Wait.UntilAsync(() => vm.CurrentText == "Alfa" && vm.Status == "Reproduciendo — fragmento 1 de 4"
            && output.PlayedSnapshot().Length == 3);
        Assert.Equal(0.25, vm.Progress);
        AssertUiMatchesEngine(vm, playback);
        Assert.Equal(0, playback.CurrentStatus.CurrentFragment);
        Assert.Equal(0, playback.CurrentStatus.CurrentParagraph);
        Assert.Equal(0, playback.CurrentStatus.FragmentStartIndex);
        Assert.Equal(4, playback.CurrentStatus.FragmentLength);
        Assert.True(vm.PauseCommand.CanExecute(null));
        Assert.False(vm.ResumeCommand.CanExecute(null));
        Assert.Equal(new[] { "WAV:Alfa", "WAV:Bravo", "WAV:Alfa" }, output.PlayedSnapshot());

        // Al liberar la salida, la sesión reiniciada en Alfa completa el documento.
        alfaGate.TrySetResult();
        await Wait.UntilAsync(() => vm.Status.StartsWith("Lectura completada", StringComparison.Ordinal));
        Assert.Equal(1.0, vm.Progress);
        Assert.Equal("0:00", vm.PlaybackPositionText);
        Assert.Equal("0:00", vm.PlaybackDurationText);
        Assert.False(vm.SkipForwardCommand.CanExecute(null));
        Assert.False(vm.SkipBackwardCommand.CanExecute(null));
        Assert.False(vm.PauseCommand.CanExecute(null));
        Assert.False(vm.ResumeCommand.CanExecute(null));
        Assert.Equal(
            new[] { "WAV:Alfa", "WAV:Bravo", "WAV:Alfa", "WAV:Bravo", "WAV:Charlie", "WAV:Delta" },
            output.PlayedSnapshot());
        _ = bravoGate;
    }

    private static void AssertUiMatchesEngine(MainViewModel vm, ISpeechPlaybackEngine engine)
    {
        var status = engine.CurrentStatus;
        Assert.Equal(PlaybackStatusFormatter.Compact(status), vm.Status);
        Assert.Equal(status.Fraction, vm.Progress);
        Assert.Equal(status.CurrentText ?? string.Empty, vm.CurrentText);
        Assert.Equal(FormatTime(status.Position), vm.PlaybackPositionText);
        Assert.Equal(FormatTime(status.Duration), vm.PlaybackDurationText);
    }

    private static string FormatTime(TimeSpan time) =>
        time < TimeSpan.Zero ? "0:00" : $"{(int)time.TotalMinutes}:{time.Seconds:D2}";

    private sealed class InlinePipeSegmenter : ITextSegmenter
    {
        public IReadOnlyList<TextSegment> Segment(string text, int maxLength)
        {
            var parts = text.Split('|');
            var result = new List<TextSegment>(parts.Length);
            var start = 0;
            for (var i = 0; i < parts.Length; i++)
            {
                result.Add(new TextSegment(parts[i], start, parts[i].Length, i, parts.Length));
                start += parts[i].Length + 1;
            }
            return result;
        }
    }

#pragma warning disable CS0067 // eventos del contrato no consumidos por el doble
    private sealed class InlineSpeechEngine : ISpeechEngine
    {
        private int _calls;
        public int SynthCalls => Volatile.Read(ref _calls);
        public string Id => "inline-synth";
        public string DisplayName => "Síntesis simulada de la interfaz";
        public string Platform => "Prueba simulada";
        public bool RequiresInternet => false;
        public string? CurrentVoiceId => null;

        public Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _calls);
            return Task.FromResult<Stream>(
                new MemoryStream(Encoding.UTF8.GetBytes($"WAV:{request.Text}")));
        }

        public Task SpeakAsync(SpeechRequest request, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SpeechVoice>>(Array.Empty<SpeechVoice>());
        public Task SelectVoiceAsync(string voiceId, CancellationToken ct = default) => Task.CompletedTask;
        public void SetRate(double rate) { }
        public void SetVolume(double volume) { }
        public void SetPitch(double pitch) { }
        public void Stop() { }
        public event EventHandler<SpeechProgress>? ProgressChanged;
        public event EventHandler<SpeechError>? ErrorOccurred;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
#pragma warning restore CS0067

    private sealed class InlineGatedOutput : IAudioOutput
    {
        private readonly object _sync = new();
        private readonly List<string> _played = new();
        private int _calls;

        public Func<int, CancellationToken, Task>? Gate { get; set; }
        public bool IsPlaying { get; private set; }
        public TimeSpan Position { get; set; }
        public TimeSpan Duration { get; set; }

        public string[] PlayedSnapshot()
        {
            lock (_sync) return _played.ToArray();
        }

        public async Task PlayAsync(Stream audio, CancellationToken ct = default)
        {
            string text;
            using (var reader = new StreamReader(audio, Encoding.UTF8, leaveOpen: true))
                text = await reader.ReadToEndAsync(ct).ConfigureAwait(false);

            int call;
            lock (_sync)
            {
                call = ++_calls;
                _played.Add(text);
                IsPlaying = true;
            }
            try
            {
                if (Gate is { } gate)
                    await gate(call, ct).ConfigureAwait(false);
            }
            finally
            {
                lock (_sync) IsPlaying = false;
            }
        }

        public Task PauseAsync(CancellationToken ct = default)
        {
            lock (_sync) IsPlaying = false;
            return Task.CompletedTask;
        }

        public Task ResumeAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            lock (_sync) IsPlaying = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken ct = default)
        {
            lock (_sync) IsPlaying = false;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
