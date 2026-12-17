using System.Text;
using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// Al detener una lectura con fragmentos ya pregenerados en el canal, el motor
/// debe liberarlos todos; si el DisposeAsync de uno falla, el fallo se reporta
/// como error recuperable y no impide drenar el resto ni completar la parada.
/// </summary>
public class PlaybackCleanupReportingTests
{
    [Fact]
    public async Task DiscardedPrefetchedStreamDisposeFailure_IsReportedAsRecoverable()
    {
        var engine = new PrefetchDisposeFailingEngine();
        var output = new BlockingFirstOutput();
        await using var playback = new SpeechPlaybackEngine(engine, output, new PipeSegmenter());

        var errors = new List<SpeechError>();
        playback.ErrorOccurred += (_, error) =>
        {
            lock (errors) errors.Add(error);
        };

        await playback.PlayAsync(new PlaybackRequest("A|B|C", PrefetchFragments: 1));

        // Con prefetch 1, tras consumir A el productor sintetiza B, lo escribe en
        // el canal y queda esperando cupo: C no llega a sintetizarse. Así el
        // único stream vivo al detener es B, que solo puede liberarse en
        // DrainAsync (el camino que antes ocultaba el fallo en Debug.WriteLine).
        await engine.SecondSynthesisFinished.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await output.FirstPlayStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(100);

        await playback.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));

        SpeechError? reported;
        lock (errors)
            reported = errors.FirstOrDefault(e =>
                e.Message.Contains("liberar el búfer de un fragmento", StringComparison.Ordinal));

        Assert.NotNull(reported);
        Assert.True(reported!.IsRecoverable);
        Assert.Equal(engine.Id, reported.EngineId);
        Assert.Equal(PlaybackState.Stopped, playback.State);
    }

    /// <summary>Segmentador mínimo: un fragmento por tramo separado por '|'.</summary>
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

    private sealed class BlockingFirstOutput : IAudioOutput
    {
        private int _plays;

        public TaskCompletionSource FirstPlayStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsPlaying { get; private set; }
        public TimeSpan Position => TimeSpan.Zero;
        public TimeSpan Duration => TimeSpan.FromSeconds(1);

        public async Task PlayAsync(Stream audio, CancellationToken ct = default)
        {
            if (Interlocked.Increment(ref _plays) == 1)
            {
                IsPlaying = true;
                FirstPlayStarted.TrySetResult();
                try
                {
                    // El primer fragmento queda sonando hasta que Stop cancele la sesión.
                    await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                }
                finally
                {
                    IsPlaying = false;
                }
            }
        }

        public Task PauseAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task ResumeAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task StopAsync(CancellationToken ct = default)
        {
            IsPlaying = false;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

#pragma warning disable CS0067 // eventos del contrato no consumidos por el doble
    private sealed class PrefetchDisposeFailingEngine : ISpeechEngine
    {
        private int _synthesisCalls;

        public TaskCompletionSource SecondSynthesisFinished { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Id => "cleanup-report";
        public string DisplayName => "Motor con streams que fallan al liberarse";
        public string Platform => "Prueba";
        public bool RequiresInternet => false;
        public string? CurrentVoiceId => null;

        public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SpeechVoice>>(Array.Empty<SpeechVoice>());

        public Task SelectVoiceAsync(string voiceId, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var call = Interlocked.Increment(ref _synthesisCalls);
            if (call == 2)
                SecondSynthesisFinished.TrySetResult();

            var bytes = Encoding.UTF8.GetBytes("WAV:" + request.Text);
            // A se reproduce con normalidad; B (prefetch) fallará al liberarse.
            return Task.FromResult<Stream>(call == 1
                ? new MemoryStream(bytes, writable: false)
                : new ThrowingDisposeStream(bytes));
        }

        public Task SpeakAsync(SpeechRequest request, CancellationToken ct = default) =>
            Task.CompletedTask;

        public void SetRate(double rate) { }
        public void SetVolume(double volume) { }
        public void SetPitch(double pitch) { }
        public void Stop() { }

        public event EventHandler<SpeechProgress>? ProgressChanged;
        public event EventHandler<SpeechError>? ErrorOccurred;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
#pragma warning restore CS0067

    private sealed class ThrowingDisposeStream : MemoryStream
    {
        public ThrowingDisposeStream(byte[] buffer) : base(buffer, writable: false) { }

        public override ValueTask DisposeAsync() =>
            throw new InvalidOperationException("Fallo simulado al liberar el búfer descartado.");
    }
}
