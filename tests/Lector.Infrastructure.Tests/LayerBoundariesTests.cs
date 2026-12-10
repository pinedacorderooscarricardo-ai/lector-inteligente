using Lector.Core.Abstractions;
using Lector.Infrastructure.Adapters;
using Xunit;

namespace Lector.Infrastructure.Tests;

public class LayerBoundariesTests
{
    [Fact]
    public void InfrastructureAdapters_ImplementApplicationContracts()
    {
        Assert.True(typeof(IPreferencesStore).IsAssignableFrom(typeof(PreferencesStoreAdapter)));
        Assert.True(typeof(IVoiceCatalog).IsAssignableFrom(typeof(VoiceCatalogAdapter)));
        Assert.True(typeof(IDocumentImportService).IsAssignableFrom(typeof(DocumentImportAdapter)));
    }

    [Fact]
    public void SharedModels_AreNotRedefinedInInfrastructure()
    {
        var forbiddenNames = new[] { "ImportedDocument", "VoiceAvailability" };
        var leaked = typeof(PreferencesStoreAdapter).Assembly.GetExportedTypes()
            .Where(type => forbiddenNames.Contains(type.Name, StringComparer.Ordinal))
            .Select(type => type.FullName!)
            .ToArray();

        Assert.True(leaked.Length == 0,
            $"Tipos de Shared redefinidos en Infrastructure: {string.Join(", ", leaked)}");
    }

    [Fact]
    public void Infrastructure_DoesNotReferenceUpperLayers()
    {
        var infrastructure = typeof(PreferencesStoreAdapter).Assembly;
        var forbidden = new[] { "Lector.App", "Lector.Cli" };

        Assert.DoesNotContain(infrastructure.GetReferencedAssemblies(),
            a => a.Name is not null && forbidden.Contains(a.Name, StringComparer.Ordinal));
    }

    [Fact]
    public void Core_DoesNotExposePlatformSpecificAudioContracts()
    {
        var core = typeof(ISpeechEngine).Assembly;

        var platformContracts = core.GetExportedTypes()
            .Where(type => type.Name == "IPlatformAudioSynthesizer")
            .Select(type => type.FullName!)
            .ToArray();

        Assert.Empty(platformContracts);
    }
}
