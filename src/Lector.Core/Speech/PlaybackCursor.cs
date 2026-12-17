using Lector.Core.Abstractions;

namespace Lector.Core.Speech;

/// <summary>
/// Posición y texto del fragmento vigente. Productor, consumidor y consultas de estado
/// comparten esta pieza para que la instantánea sea coherente sin exponer campos
/// sueltos del motor.
/// </summary>
internal sealed class PlaybackCursor
{
    private readonly object _sync = new();
    private int _currentFragment;
    private int _totalFragments;
    private string _text = string.Empty;
    private int _paragraphIndex;
    private int _totalParagraphs;
    private int _startIndex;
    private int _length;
    private TimeSpan _pausedPosition;
    private TimeSpan _pausedDuration;

    /// <summary>
    /// Estado completo del cursor. Los campos de párrafo y rango de caracteres se
    /// derivan del <see cref="TextSegment"/> vigente; si el segmentador no declara
    /// párrafos (<c>ParagraphCount == 0</c>), cada fragmento cuenta como un párrafo.
    /// </summary>
    public readonly record struct Snapshot(
        int Current,
        int Total,
        string Text,
        int ParagraphIndex,
        int TotalParagraphs,
        int StartIndex,
        int Length);

    public void Reset(int totalFragments, TextSegment? first = null)
    {
        lock (_sync)
        {
            // Al reanudar un salto, el cursor debe nacer ya en el fragmento
            // destino: si naciera en 0, un salto encadenado inmediato calcularía
            // su destino relativo desde el origen y no desde el destino vigente.
            _currentFragment = first?.FragmentIndex ?? 0;
            _totalFragments = totalFragments;
            _text = first?.Text ?? string.Empty;
            ApplySegment(first);
            _pausedPosition = TimeSpan.Zero;
            _pausedDuration = TimeSpan.Zero;
        }
    }

    public void MoveTo(TextSegment segment)
    {
        lock (_sync)
        {
            _currentFragment = segment.FragmentIndex;
            _text = segment.Text;
            ApplySegment(segment);
        }
    }

    private void ApplySegment(TextSegment? segment)
    {
        if (segment is null)
        {
            _paragraphIndex = 0;
            _totalParagraphs = 0;
            _startIndex = 0;
            _length = 0;
            return;
        }

        _startIndex = segment.StartIndex;
        _length = segment.Length;
        if (segment.ParagraphCount > 0)
        {
            _paragraphIndex = segment.ParagraphIndex;
            _totalParagraphs = segment.ParagraphCount;
        }
        else
        {
            _paragraphIndex = segment.FragmentIndex;
            _totalParagraphs = _totalFragments;
        }
    }

    public void SetPausedPosition(TimeSpan position, TimeSpan duration)
    {
        lock (_sync)
        {
            _pausedPosition = position;
            _pausedDuration = duration;
        }
    }

    public Snapshot Take()
    {
        lock (_sync)
            return new Snapshot(_currentFragment, _totalFragments, _text,
                _paragraphIndex, _totalParagraphs, _startIndex, _length);
    }

    public (TimeSpan Position, TimeSpan Duration) PausedPosition()
    {
        lock (_sync)
            return (_pausedPosition, _pausedDuration);
    }
}
