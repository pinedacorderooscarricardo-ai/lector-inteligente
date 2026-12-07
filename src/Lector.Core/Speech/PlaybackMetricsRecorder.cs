using System.Diagnostics;
using Lector.Core.Audio;
using Lector.Shared.Models;

namespace Lector.Core.Speech;

/// <summary>
/// Registro de métricas de una sesión. Concentra el reloj, los contadores y el candado
/// que antes vivían repartidos por el motor, de modo que el reproductor solo notifica
/// hechos y nunca manipula el objeto de métricas directamente.
/// </summary>
internal sealed class PlaybackMetricsRecorder
{
    private readonly object _sync = new();
    private PlaybackMetrics _metrics = new();
    private Stopwatch? _sessionClock;
    private WavFormatInfo? _firstFormat;
    private TimeSpan _interFragmentSum;
    private TimeSpan _maxInterFragmentGap;
    private int _interFragmentCount;

    public PlaybackMetrics Snapshot()
    {
        lock (_sync)
            return _metrics.Snapshot();
    }

    public TimeSpan SessionElapsed
    {
        get
        {
            lock (_sync)
                return _sessionClock?.Elapsed ?? TimeSpan.Zero;
        }
    }

    public void StartSession(long generation, int totalFragments, int prefetchTarget)
    {
        lock (_sync)
        {
            _metrics = new PlaybackMetrics
            {
                Generation = generation,
                StartedAt = DateTimeOffset.UtcNow,
                TotalFragments = totalFragments,
                AdaptivePrefetchTarget = prefetchTarget
            };
            _sessionClock = Stopwatch.StartNew();
            _firstFormat = null;
            _interFragmentSum = TimeSpan.Zero;
            _maxInterFragmentGap = TimeSpan.Zero;
            _interFragmentCount = 0;
        }
    }

    public void RecordSynthesis(TimeSpan elapsed, int prefetchTarget)
    {
        lock (_sync)
        {
            _metrics.TotalSynthesisTime += elapsed;
            _metrics.SynthesizedFragments++;
            _metrics.AdaptivePrefetchTarget = prefetchTarget;
        }
    }

    public void RecordSkippedSynthesis()
    {
        lock (_sync)
            _metrics.SkippedFragments++;
    }

    /// <summary>Registra el formato del WAV y devuelve si difiere del primero visto.</summary>
    public bool TryAcceptFormat(WavFormatInfo format)
    {
        lock (_sync)
        {
            var mismatch = _firstFormat is { } first && first != format;
            _firstFormat ??= format;
            return mismatch;
        }
    }

    public void RecordFormatMismatch()
    {
        lock (_sync)
            _metrics.FormatMismatches++;
    }

    public void RecordPrefetchPeak(int pendingFragments)
    {
        lock (_sync)
            _metrics.PrefetchPeak = Math.Max(_metrics.PrefetchPeak, pendingFragments);
    }

    public void RecordFirstFragment(TimeSpan elapsed)
    {
        lock (_sync)
        {
            if (_metrics.TimeToFirstFragment == TimeSpan.Zero)
                _metrics.TimeToFirstFragment = elapsed;
        }
    }

    public void RecordInterFragmentGap(TimeSpan gap)
    {
        lock (_sync)
        {
            if (gap < TimeSpan.Zero)
                gap = TimeSpan.Zero;
            _interFragmentSum += gap;
            _interFragmentCount++;
            if (gap > _maxInterFragmentGap)
                _maxInterFragmentGap = gap;
        }
    }

    public void RecordPlayed()
    {
        lock (_sync)
            _metrics.PlayedFragments++;
    }

    public void RecordPlayback(TimeSpan elapsed, int activeStreams)
    {
        lock (_sync)
        {
            _metrics.TotalPlaybackTime += elapsed;
            _metrics.ActiveAudioStreamsPeak = Math.Max(_metrics.ActiveAudioStreamsPeak, activeStreams);
        }
    }

    public void RecordStopResponse(TimeSpan elapsed, int prefetchTarget)
    {
        lock (_sync)
        {
            _metrics.StopResponseTime = elapsed;
            _metrics.AdaptivePrefetchTarget = prefetchTarget;
        }
    }

    public void CompleteSession(int prefetchTarget)
    {
        lock (_sync)
        {
            _metrics.AdaptivePrefetchTarget = prefetchTarget;
            _metrics.MaxInterFragmentGap = _maxInterFragmentGap;
            _metrics.AverageInterFragmentGap = _interFragmentCount == 0
                ? TimeSpan.Zero
                : TimeSpan.FromTicks(_interFragmentSum.Ticks / _interFragmentCount);
        }
    }
}
