using System.Text;
using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// El motor directo valida la petición antes de crear la sesión o reservar el
/// sintetizador: un parámetro inválido falla desde PlayAsync sin publicar
/// Preparing/Playing ni invocar al proveedor. El texto vacío conserva la salida Idle.
/// </summary>
public class DirectSpeechPlaybackValidationTests
{
    [Theory]
    [InlineData(0.09, 1.0, 1.0, "Rate")]
    [InlineData(5.01, 1.0, 1.0, "Rate")]
    [InlineData(double.NaN, 1.0, 1.0, "Rate")]
    [InlineData(1.0, -0.01, 1.0, "Volume")]
    [InlineData(1.0, 1.01, 1.0, "Volume")]
    [InlineData(1.0, 1.0, -0.01, "Pitch")]
    [InlineData(1.0, 1.0, 2.01, "Pitch")]
    public async Task PlayAsync_InvalidParameter_FailsBeforeSessionOrLease(
        double rate, double volume, double pitch, string parameterName)
    {
        var engine = new RecordingSpeechEngine();
        var coordinator = new CountingCoordinator();
        await using var playback = new DirectSpeechPlaybackEngine(
            engine, new PipeSegmenter(), coordinator);
        var statuses = new List<PlaybackState>();
        playback.StatusChanged += (_, status) => statuses.Add(status.State);

        var ex = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            playback.PlayAsync(new PlaybackRequest(
                "A|B", Rate: rate, Volume: volume, Pitch: pitch)));

        Assert.Equal(parameterName, ex.ParamName);
        Assert.Equal(0, coordinator.PlaybackAcquisitions);
        Assert.Equal(0, engine.SpeakCalls);
        Assert.Equal(PlaybackState.Idle, playback.State);
        Assert.DoesNotContain(PlaybackState.Preparing, statuses);
        Assert.DoesNotContain(PlaybackState.Playing, statuses);
    }

    [Fact]
    public async Task PlayAsync_EmptyText_EndsIdleWithoutSpeakingOrLease()
    {
        var engine = new RecordingSpeechEngine();
        var coordinator = new CountingCoordinator();
        await using var playback = new DirectSpeechPlaybackEngine(
            engine, null, coordinator);

        await playback.PlayAsync(new PlaybackRequest("   "));

        Assert.Equal(PlaybackState.Idle, playback.State);
        Assert.Equal(0, engine.SpeakCalls);
        Assert.Equal(0, coordinator.PlaybackAcquisitions);
        Assert.Equal(0, playback.CurrentStatus.TotalFragments);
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

    private sealed class CountingCoordinator : ISpeechEngineCoordinator
    {
        private readonly SpeechEngineCoordinator _inner = new();

        public int PlaybackAcquisitions
        {
            get => Volatile.Read(ref _playbackAcquisitions);
        }

        private int _playbackAcquisitions;

        public bool IsPlaybackActive(string engineId) => _inner.IsPlaybackActive(engineId);

        public Task<IDisposable> AcquirePlaybackAsync(string engineId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _playbackAcquisitions);
            return _inner.AcquirePlaybackAsync(engineId, ct);
        }

        public Task<IDisposable> AcquireVoiceOperationAsync(string engineId,
            SpeechEngineVoiceAccess access = SpeechEngineVoiceAccess.WaitForPlayback,
            CancellationToken ct = default) =>
            _inner.AcquireVoiceOperationAsync(engineId, access, ct);
    }

#pragma warning disable CS0067 // eventos del contrato no consumidos por el doble
    private sealed class RecordingSpeechEngine : ISpeechEngine
    {
        private int _speakCalls;

        public int SpeakCalls => Volatile.Read(ref _speakCalls);
        public string Id => "direct-validation";
        public string DisplayName => "Motor de validación";
        public string Platform => "Prueba";
        public bool RequiresInternet => false;
        public string? CurrentVoiceId => null;

        public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SpeechVoice>>(Array.Empty<SpeechVoice>());

        public Task SelectVoiceAsync(string voiceId, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default) =>
            Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(request.Text)));

        public Task SpeakAsync(SpeechRequest request, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _speakCalls);
            return Task.CompletedTask;
        }

        public void SetRate(double rate) { }
        public void SetVolume(double volume) { }
        public void SetPitch(double pitch) { }
        public void Stop() { }

        public event EventHandler<SpeechProgress>? ProgressChanged;
        public event EventHandler<SpeechError>? ErrorOccurred;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
#pragma warning restore CS0067
}
