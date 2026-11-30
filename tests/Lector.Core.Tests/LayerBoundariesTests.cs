using System.Reflection;
using Lector.Core.Abstractions;
using Lector.Core.Reading;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

public class LayerBoundariesTests
{
    private static readonly string[] ForbiddenCoreReferences =
    {
        "Lector.Infrastructure", "Lector.App", "Lector.Cli",
        "Lector.Infrastructure.Tests", "Lector.Cli.Tests",
        "Microsoft.Maui", "WinRT", "Microsoft.Windows",
        "System.Speech", "Windows", "Android"
    };

    [Fact]
    public void SharedModels_AreOwnedBySharedAssembly()
    {
        var shared = typeof(SpeechVoice).Assembly;

        Assert.Equal(shared, typeof(ImportedDocument).Assembly);
        Assert.Equal(shared, typeof(VoiceAvailability).Assembly);
    }

    [Fact]
    public void Shared_ReferencesNoLectorAssembly()
    {
        var shared = typeof(SpeechVoice).Assembly;

        Assert.DoesNotContain(shared.GetReferencedAssemblies(),
            a => a.Name!.StartsWith("Lector.", StringComparison.Ordinal));
    }

    [Fact]
    public void Core_OwnsApplicationContractsAndReferencesNoUpperLayers()
    {
        var core = typeof(ReadingCoordinator).Assembly;

        Assert.Equal(core, typeof(IPreferencesStore).Assembly);
        Assert.Equal(core, typeof(IVoiceCatalog).Assembly);
        Assert.Equal(core, typeof(IDocumentImportService).Assembly);
        Assert.DoesNotContain(core.GetReferencedAssemblies(),
            a => ForbiddenCoreReferences.Any(f => a.Name!.StartsWith(f, StringComparison.Ordinal)));
    }

    [Fact]
    public void CodeReadingEngineContract_HasNoDefaultImplementations()
    {
        // DIM-2: un contrato con cuerpo propio acopla Core a concretos (LanguageDetector)
        // y facilita que un motor falso herede comportamiento sin implementarlo.
        var methods = typeof(ICodeReadingEngine).GetMethods(BindingFlags.Public | BindingFlags.Instance);

        Assert.NotEmpty(methods);
        Assert.All(methods, method => Assert.True(method.IsAbstract,
            $"{method.Name} tiene implementacion por defecto en ICodeReadingEngine."));
    }
}
