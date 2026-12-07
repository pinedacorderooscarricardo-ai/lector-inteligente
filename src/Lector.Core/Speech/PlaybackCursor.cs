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
    private TimeSpan _pausedPosition;
    private TimeSpan _pausedDuration;

    public void Reset(int totalFragments, string firstText)
    {
        lock (_sync)
        {
            _currentFragment = 0;
            _totalFragments = totalFragments;
            _text = firstText;
            _pausedPosition = TimeSpan.Zero;
            _pausedDuration = TimeSpan.Zero;
        }
    }

    public void MoveTo(int fragment, string text)
    {
        lock (_sync)
        {
            _currentFragment = fragment;
            _text = text;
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

    public (int Current, int Total, string Text) Snapshot()
    {
        lock (_sync)
            return (_currentFragment, _totalFragments, _text);
    }

    public (TimeSpan Position, TimeSpan Duration) PausedPosition()
    {
        lock (_sync)
            return (_pausedPosition, _pausedDuration);
    }
}
