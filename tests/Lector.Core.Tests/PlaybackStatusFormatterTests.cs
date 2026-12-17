using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

public class PlaybackStatusFormatterTests
{
    [Fact]
    public void FullFormatKeepsCliContract()
    {
        var idle = new PlaybackStatus(PlaybackState.Idle, 0, 0, 0, null);
        var playing = new PlaybackStatus(PlaybackState.Playing, 2, 5, 0.6, null);

        Assert.Equal("Estado: Idle", PlaybackStatusFormatter.Full(idle));
        Assert.Equal("Estado: Playing | fragmento 3/5", PlaybackStatusFormatter.Full(playing));
    }

    [Fact]
    public void CompactFormatKeepsUiContract()
    {
        var idle = new PlaybackStatus(PlaybackState.Completed, 0, 0, 0, null);
        var playing = new PlaybackStatus(PlaybackState.Playing, 2, 5, 0.6, null);

        Assert.Equal("Lectura completada", PlaybackStatusFormatter.Compact(idle));
        Assert.Equal("Reproduciendo — fragmento 3 de 5", PlaybackStatusFormatter.Compact(playing));
    }
}
