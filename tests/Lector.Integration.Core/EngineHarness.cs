using System.Security.Cryptography;
using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Integration.Support;
using Lector.Shared.Models;

namespace Lector.Integration.Core;

/// <summary>
/// Arnés de integración de clase A: motor de reproducción real, segmentador
/// lingüístico real y coordinador real; solo el proveedor de síntesis es el tono
/// sintético determinista (NO TTS real) y la salida de audio es en memoria (sin
/// hardware de audio). Todo lo que se valida del pipeline es el código real.
/// </summary>
internal sealed class EngineHarness : IAsyncDisposable
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);

    public EngineHarness(SyntheticToneProvider? provider = null, string? tempDirectory = null)
    {
        Provider = provider ?? new SyntheticToneProvider();
        if (tempDirectory is not null)
            Provider.TempDirectory = tempDirectory;
        Output = new CapturingAudioOutput();
        Coordinator = new SpeechEngineCoordinator();
        Engine = new SpeechPlaybackEngine(Provider, Output, new LinguisticSegmenter(), Coordinator);
        Status = new StatusRecorder(Engine);
    }

    public SyntheticToneProvider Provider { get; }
    public CapturingAudioOutput Output { get; }
    public SpeechEngineCoordinator Coordinator { get; }
    public SpeechPlaybackEngine Engine { get; }
    public StatusRecorder Status { get; }

    public static IReadOnlyList<TextSegment> Segment(string text, int maxFragmentLength) =>
        new LinguisticSegmenter().Segment(text, maxFragmentLength);

    public static IReadOnlyList<string> ExpectedHashes(SyntheticToneProvider provider,
        IReadOnlyList<TextSegment> segments, string? voiceId = null, double rate = 1.0,
        double volume = 1.0, double pitch = 1.0, string? culture = null) =>
        segments.Select(segment => Hash(provider.Render(
            new SpeechRequest(segment.Text, voiceId, rate, volume, pitch, culture)))).ToArray();

    public static IReadOnlyList<string> Hashes(IEnumerable<CapturedPlay> plays) =>
        plays.Select(play => Hash(play.Bytes)).ToArray();

    public static IReadOnlyList<string> Hashes(IEnumerable<byte[]> buffers) =>
        buffers.Select(Hash).ToArray();

    public static string Hash(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public async ValueTask DisposeAsync()
    {
        Status.Dispose();
        await Engine.DisposeAsync();
        await Output.DisposeAsync();
        await Provider.DisposeAsync();
    }
}
