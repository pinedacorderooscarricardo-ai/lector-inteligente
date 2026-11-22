namespace Lector.Shared.Models;

/// <summary>
/// Mediciones de una sesión de reproducción. Se registran con relojes reales del
/// motor; los valores son cero hasta que ocurre el hecho que los alimenta. No se
/// trata de una medición de audio acústico: las transiciones reales deben medirse
/// en dispositivo con los procedimientos descritos en la documentación.
/// </summary>
public sealed class PlaybackMetrics
{
    public long Generation { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public int TotalFragments { get; set; }
    public int SynthesizedFragments { get; set; }
    public int PlayedFragments { get; set; }
    public int SkippedFragments { get; set; }
    public int PrefetchPeak { get; set; }
    public int AdaptivePrefetchTarget { get; set; }
    public int ActiveAudioStreamsPeak { get; set; }
    public int FormatMismatches { get; set; }
    public TimeSpan TimeToFirstFragment { get; set; }
    public TimeSpan TotalSynthesisTime { get; set; }
    public TimeSpan TotalPlaybackTime { get; set; }
    public TimeSpan MaxInterFragmentGap { get; set; }
    public TimeSpan AverageInterFragmentGap { get; set; }
    public TimeSpan StopResponseTime { get; set; }

    /// <summary>Copia superficial para observar sin exponer el objeto mutable del motor.</summary>
    public PlaybackMetrics Snapshot() => (PlaybackMetrics)MemberwiseClone();
}
