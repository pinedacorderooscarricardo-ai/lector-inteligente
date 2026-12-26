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
    private (TimeSpan Position, TimeSpan Duration) OutputPosition(PlaybackState state)
    {
        if (state is PlaybackState.Playing or PlaybackState.Paused)
            return (SafeOutputPosition(), SafeOutputDuration());
        return (TimeSpan.Zero, TimeSpan.Zero);
    }

    private TimeSpan SafeOutputPosition()
    {
        try { return _output.Position; }
        catch (ObjectDisposedException) { return TimeSpan.Zero; }
    }

    private TimeSpan SafeOutputDuration()
    {
        try { return _output.Duration; }
        catch (ObjectDisposedException) { return TimeSpan.Zero; }
    }

    private void Fail(long generation, string message, Exception? exception = null)
    {
        ReportError(new SpeechError(_engine.Id, message, false, exception));
        if (_states.TryTransition(generation, PlaybackState.Error))
            RaiseStatus(PlaybackState.Error, message: message);
    }

    /// <summary>
    /// Diagnóstico estructurado de una sesión: la generación identifica y
    /// correlaciona la operación y el texto del usuario nunca se registra.
    /// </summary>
    private void Log(DiagnosticLevel level, long generation, string message, Exception? exception = null) =>
        Safe(() => _diagnostics.Log(level, nameof(SpeechPlaybackEngine),
            $"[sesión {generation}] {message}", exception));

    /// <summary>Embudo de errores del motor: avisa a la UI y deja rastro de diagnóstico.</summary>
    private void ReportError(SpeechError error)
    {
        Safe(() => ErrorOccurred?.Invoke(this, error));
        Log(error.IsRecoverable ? DiagnosticLevel.Warning : DiagnosticLevel.Error,
            Interlocked.Read(ref _generation), $"{error.EngineId}: {error.Message}", error.Exception);
    }

    /// <summary>
    /// Publica una instantánea coherente del cursor. El texto puede sobrescribirse
    /// (por ejemplo, al detenerse); el resto de campos se leen de una sola vez.
    /// </summary>
    private void RaiseStatus(PlaybackState state, string? text = null, string? message = null)
    {
        var cursor = _cursor.Take();
        var (pos, dur) = state == PlaybackState.Paused
            ? _cursor.PausedPosition()
            : OutputPosition(state);
        Safe(() => StatusChanged?.Invoke(this, new PlaybackStatus(state, cursor.Current, cursor.Total,
            PlaybackProgress.Fraction(cursor.Current, cursor.Total), text ?? cursor.Text, message, pos, dur,
            Interlocked.Read(ref _generation), cursor.ParagraphIndex, cursor.TotalParagraphs,
            cursor.StartIndex, cursor.Length)));
    }

    /// <summary>Un suscriptor que lanza no debe romper la máquina de estados ni el worker.</summary>
    private static void Safe(Action action)
    {
        try { action(); }
        catch { /* un suscriptor no rompe el motor */ }
    }

    private sealed record PreparedFragment(TextSegment Segment, Stream Audio);
}
