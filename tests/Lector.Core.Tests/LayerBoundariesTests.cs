using Lector.Core.Reading;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

public class LayerBoundariesTests
{
    [Fact]
    public void SharedModels_AreOwnedBySharedAssembly()
    {
        var shared = typeof(SpeechVoice).Assembly;

        Assert.Equal(shared, typeof(ImportedDocument).Assembly);
        Assert.Equal(shared, typeof(VoiceAvailability).Assembly);
    }
}
