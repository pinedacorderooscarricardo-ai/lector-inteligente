using System.Text;
using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// Skip por fragmento (SkipAsync): salta dentro de la sesión vigente reanudando
/// desde el destino con la misma petición. Cubre el motor con búfer y el directo.
/// </summary>
public class PlaybackSkipTests
{
    [Fact]
    public async Task Buffered_SkipForward_PlaysFromTargetAndCompletes()
    {
        var engine = new SkipSynthesisEngine();
        var output = new BlockingFirstPlayOutput();
        await using var playback = new SpeechPlaybackEngine(engine, output, new PipeSegmenter());

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D"));
        await output.FirstPlayStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await playback.SkipAsync(2).WaitAsync(TimeSpan.FromSeconds(10));
        await WaitForStateAsync(playback, PlaybackState.Completed);

        // A empezó a sonar; al saltar +2 la sesión se reinicia en C y termina el texto.
        Assert.Equal(new[] { "WAV:A", "WAV:C", "WAV:D" }, output.PlayedSnapshot());
    }

    [Fact]
    public async Task Buffered_SkipBackwardAtStart_IsNoOp()
    {
        var engine = new SkipSynthesisEngine();
        var output = new BlockingFirstPlayOutput();
        await using var playback = new SpeechPlaybackEngine(engine, output, new PipeSegmenter());

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D"));
        await output.FirstPlayStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await playback.SkipAsync(-1).WaitAsync(TimeSpan.FromSeconds(10));

        // Sin efecto: la sesión sigue activa sobre el primer fragmento (Buffering
        // mientras suena el primero si el consumidor ganó la carrera al pipeline).
        Assert.True(PlaybackStateMachine.IsActive(playback.State),
            $"Estado inesperado tras el no-op: {playback.State}");
        Assert.Equal(new[] { "WAV:A" }, output.PlayedSnapshot());

        await playback.StopAsync();
    }

    [Fact]
    public async Task Direct_SkipForward_PlaysFromTargetAndCompletes()
    {
        var engine = new BlockingFirstSpeakEngine();
        await using var playback = new DirectSpeechPlaybackEngine(engine, new PipeSegmenter());

        await playback.PlayAsync(new PlaybackRequest("A|B|C|D"));
        await engine.FirstSpeakStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await playback.SkipAsync(1).WaitAsync(TimeSpan.FromSeconds(10));
        await WaitForStateAsync(playback, PlaybackState.Completed);

        Assert.Equal(new[] { "A", "B", "C", "D" }, engine.SpokenSnapshot());
    }

    [Fact]
    public async Task Skip_WithoutActiveSession_IsNoOp()
    {
        var engine = new SkipSynthesisEngine();
        var output = new BlockingFirstPlayOutput();
        await using var playback = new SpeechPlaybackEngine(engine, output, new PipeSegmenter());

        await playback.SkipAsync(3).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(PlaybackState.Idle, playback.State);
        Assert.Empty(output.PlayedSnapshot());
    }

    private static async Task WaitForStateAsync(ISpeechPlaybackEngine playback, PlaybackState state)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (playback.State != state)
        {
            cts.Token.ThrowIfCancellationRequested();
            await Task.Delay(10, cts.Token);
        }
    }

    /// <summary>Segmentador mínimo para las pruebas: un fragmento por tramo separado por '|'.</summary>
    private sealed class PipeSegmenter : ITextSegmenter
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

#pragma warning disable CS0067 // eventos del contrato no consumidos por los dobles
    private sealed class SkipSynthesisEngine : ISpeechEngine
    {
        public string Id => "skip-synth";
        public string DisplayName => "Síntesis para salto";
        public string Platform => "Prueba";
        public bool RequiresInternet => false;
        public string? CurrentVoiceId => null;

        public Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default) =>
            Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes($"WAV:{request.Text}")));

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

    private sealed class BlockingFirstPlayOutput : IAudioOutput
    {
        private readonly object _sync = new();
        private readonly List<string> _played = new();
        private int _playCalls;

        public readonly TaskCompletionSource FirstPlayStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource ReleaseFirstPlay =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsPlaying { get; private set; }
        public TimeSpan Position { get; set; }
        public TimeSpan Duration { get; set; } = TimeSpan.FromSeconds(1);

        public string[] PlayedSnapshot()
        {
            lock (_sync) return _played.ToArray();
        }

        public async Task PlayAsync(Stream audio, CancellationToken ct = default)
        {
            string text;
            using (var reader = new StreamReader(audio, Encoding.UTF8, leaveOpen: true))
                text = await reader.ReadToEndAsync(ct).ConfigureAwait(false);

            var call = Interlocked.Increment(ref _playCalls);
            lock (_sync)
            {
                _played.Add(text);
                IsPlaying = true;
            }

            if (call == 1)
            {
                FirstPlayStarted.TrySetResult();
                await ReleaseFirstPlay.Task.WaitAsync(ct).ConfigureAwait(false);
            }

            lock (_sync) IsPlaying = false;
        }

        public Task PauseAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task ResumeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken ct = default)
        {
            // Ojo: NO liberar la compuerta aquí. El arranque de cada sesión ya llama
            // a StopAsync (StopCore) y liberaría la primera reproducción antes de
            // bloquearla; el bloqueo real se cancela por el token de la sesión.
            lock (_sync) IsPlaying = false;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class BlockingFirstSpeakEngine : ISpeechEngine
    {
        private readonly object _sync = new();
        private readonly List<string> _spoken = new();
        private int _speakCalls;
        private int _firstInProgress;

        public readonly TaskCompletionSource FirstSpeakStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource ReleaseFirstSpeak =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Id => "skip-direct";
        public string DisplayName => "Directo para salto";
        public string Platform => "Prueba";
        public bool RequiresInternet => false;
        public string? CurrentVoiceId => null;

        public string[] SpokenSnapshot()
        {
            lock (_sync) return _spoken.ToArray();
        }

        public async Task SpeakAsync(SpeechRequest request, CancellationToken ct = default)
        {
            var call = Interlocked.Increment(ref _speakCalls);
            lock (_sync) _spoken.Add(request.Text);

            if (call == 1)
            {
                Volatile.Write(ref _firstInProgress, 1);
                FirstSpeakStarted.TrySetResult();
                await ReleaseFirstSpeak.Task.WaitAsync(ct).ConfigureAwait(false);
            }
        }

        public Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default) =>
            Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes($"WAV:{request.Text}")));

        public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SpeechVoice>>(Array.Empty<SpeechVoice>());
        public Task SelectVoiceAsync(string voiceId, CancellationToken ct = default) => Task.CompletedTask;
        public void SetRate(double rate) { }
        public void SetVolume(double volume) { }
        public void SetPitch(double pitch) { }

        public void Stop()
        {
            if (Volatile.Read(ref _firstInProgress) != 0)
                ReleaseFirstSpeak.TrySetResult();
        }

        public event EventHandler<SpeechProgress>? ProgressChanged;
        public event EventHandler<SpeechError>? ErrorOccurred;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
#pragma warning restore CS0067
}
