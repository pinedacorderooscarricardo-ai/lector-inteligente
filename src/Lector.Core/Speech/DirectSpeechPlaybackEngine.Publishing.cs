using System.Diagnostics;
using Lector.Core.Abstractions;
using Lector.Shared.Enums;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Core.Speech;

public sealed partial class DirectSpeechPlaybackEngine
{
    private (string Text, int Current, int Total) Snapshot()
    {
        lock (_sync)
            return (_currentText, _currentFragment, _totalFragments);
    }

    /// <summary>
    /// Posición de párrafo y rango de caracteres del fragmento indicado. Si el
    /// segmentador no declaró párrafos, cada fragmento cuenta como uno (mismo
    /// criterio que <see cref="ParagraphNavigation"/>).
    /// </summary>
    private (int Paragraph, int TotalParagraphs, int StartIndex, int Length) PositionLocked(
        int current, int total)
    {
        if (_activeSegments is { } segments && total == segments.Count &&
            current >= 0 && current < total)
        {
            var segment = segments[current];
            return segment.ParagraphCount > 0
                ? (segment.ParagraphIndex, segment.ParagraphCount, segment.StartIndex, segment.Length)
                : (current, total, segment.StartIndex, segment.Length);
        }
        return (0, 0, 0, 0);
    }

    /// <summary>
    /// Cambia de estado, actualiza la instantánea visible y publica el evento
    /// como una unidad frente a otras transiciones: la secuencia de eventos
    /// nunca muestra Playing/Paused de una sesión después del Stopped de la
    /// siguiente. Los suscriptores se invocan dentro de <see cref="_publishSync"/>
    /// (reentrante en el mismo hilo): no deben bloquearse esperando a este motor.
    /// </summary>
    private bool Transition(long generation, PlaybackState state, string text, int current, int total) =>
        PublishTransition(generation, state, text, current, total, PublishMode.Transition);

    private bool TryFinishAndPublish(long generation, PlaybackState state, string text, int current, int total) =>
        PublishTransition(generation, state, text, current, total, PublishMode.Finish);

    private bool TryCompleteStopAndPublish(long generation, PlaybackState state, string text,
        int current, int total) =>
        PublishTransition(generation, state, text, current, total, PublishMode.CompleteStop);

    private enum PublishMode { Transition, Finish, CompleteStop }

    private bool PublishTransition(long generation, PlaybackState state, string text,
        int current, int total, PublishMode mode)
    {
        lock (_publishSync)
        {
            var accepted = mode switch
            {
                PublishMode.Finish => _states.TryFinish(generation, state),
                PublishMode.CompleteStop => _states.TryCompleteStop(generation),
                _ => _states.TryTransition(generation, state)
            };
            if (!accepted)
                return false;

            lock (_sync)
            {
                _currentText = text;
                _currentFragment = current;
                _totalFragments = total;
            }

            var (paragraph, paragraphs, start, length) = PositionLocked(current, total);
            Safe(() => StatusChanged?.Invoke(this, new PlaybackStatus(state, current, total,
                PlaybackProgress.Fraction(current, total), text,
                SessionGeneration: generation,
                CurrentParagraph: paragraph, TotalParagraphs: paragraphs,
                FragmentStartIndex: start, FragmentLength: length)));
            return true;
        }
    }

    /// <summary>
    /// Diagnóstico estructurado de una sesión: la generación identifica y
    /// correlaciona la operación y el texto del usuario nunca se registra.
    /// </summary>
    private void Log(DiagnosticLevel level, long generation, string message, Exception? exception = null) =>
        Safe(() => _diagnostics.Log(level, nameof(DirectSpeechPlaybackEngine),
            $"[sesión {generation}] {message}", exception));

    /// <summary>Embudo de errores del motor: avisa a la UI y deja rastro de diagnóstico.</summary>
    private void ReportError(SpeechError error)
    {
        Safe(() => ErrorOccurred?.Invoke(this, error));
        Log(error.IsRecoverable ? DiagnosticLevel.Warning : DiagnosticLevel.Error,
            _states.Generation, $"{error.EngineId}: {error.Message}", error.Exception);
    }

    /// <summary>Un suscriptor que lanza no debe romper el worker ni la máquina de estados.</summary>
    private static void Safe(Action action)
    {
        try { action(); }
        catch { /* un suscriptor no rompe el reproductor */ }
    }
}
