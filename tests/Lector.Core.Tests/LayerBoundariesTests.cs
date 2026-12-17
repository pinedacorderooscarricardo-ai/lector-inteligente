using System.Reflection;
using System.Xml.Linq;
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
        "System.Speech", "Windows", "Android",
        // Hosting/plataforma: Core es lógica pura y no debe arrastrarlos.
        "Microsoft.Extensions", "Microsoft.AspNetCore", "Microsoft.Data.Sqlite", "SQLitePCL"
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

    [Fact]
    public void CoreAndShared_ProjectsDeclareNoPackageReferences()
    {
        var root = FindRepositoryRoot();

        Assert.Empty(ReadPackageReferences(Path.Combine(root, "src", "Lector.Core", "Lector.Core.csproj")));
        Assert.Empty(ReadPackageReferences(Path.Combine(root, "src", "Lector.Shared", "Lector.Shared.csproj")));
    }

    [Fact]
    public void Presentation_DeclaresNoPackagesAndDoesNotReferenceMaui()
    {
        var root = FindRepositoryRoot();
        var projectDir = Path.Combine(root, "src", "Lector.Presentation");
        var csproj = Path.Combine(projectDir, "Lector.Presentation.csproj");

        Assert.Empty(ReadPackageReferences(csproj));

        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(projectDir, "*.*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .Where(path => !path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(part => part is "bin" or "obj")))
        {
            var lineNumber = 0;
            foreach (var line in File.ReadLines(file))
            {
                lineNumber++;
                var trimmed = line.TrimStart();
                if (trimmed.StartsWith("//", StringComparison.Ordinal)) continue;
                if (trimmed.Contains("Microsoft.Maui", StringComparison.Ordinal) ||
                    trimmed.Contains("using Microsoft.Maui", StringComparison.Ordinal))
                    violations.Add($"{Path.GetRelativePath(root, file)}:{lineNumber}: {trimmed}");
            }
        }

        Assert.True(violations.Count == 0,
            "Lector.Presentation debe permanecer independiente de MAUI:\n" + string.Join('\n', violations));
    }

    [Fact]
    public void SourceProjects_FollowTheLayerDirection()
    {
        var root = FindRepositoryRoot();

        Assert.Empty(ReadProjectReferences(Path.Combine(root, "src", "Lector.Shared", "Lector.Shared.csproj")));
        Assert.Equal(new[] { "Lector.Shared" },
            ReadProjectReferences(Path.Combine(root, "src", "Lector.Core", "Lector.Core.csproj")));
        Assert.Equal(new[] { "Lector.Core", "Lector.Shared" },
            ReadProjectReferences(Path.Combine(root, "src", "Lector.Infrastructure", "Lector.Infrastructure.csproj")));
        // Presentación depende solo de contratos/modelos; no conoce adaptadores ni hosts.
        Assert.Equal(new[] { "Lector.Core", "Lector.Shared" },
            ReadProjectReferences(Path.Combine(root, "src", "Lector.Presentation", "Lector.Presentation.csproj")));

        var app = ReadProjectReferences(Path.Combine(root, "src", "Lector.App", "Lector.App.csproj"));
        Assert.Contains("Lector.Core", app);
        Assert.Contains("Lector.Infrastructure", app);
        Assert.Contains("Lector.Presentation", app);
        Assert.Contains("Lector.Shared", app);
        Assert.DoesNotContain("Lector.Cli", app);

        var cli = ReadProjectReferences(Path.Combine(root, "src", "Lector.Cli", "Lector.Cli.csproj"));
        Assert.Contains("Lector.Core", cli);
        Assert.Contains("Lector.Infrastructure", cli);
        Assert.Contains("Lector.Shared", cli);
        Assert.DoesNotContain("Lector.App", cli);
        Assert.DoesNotContain("Lector.Presentation", cli);
    }

    [Fact]
    public void TestProjects_DeclareDirectReferencesToTheProjectsTheyUse()
    {
        var root = FindRepositoryRoot();

        Assert.Contains("Lector.Shared",
            ReadProjectReferences(Path.Combine(root, "tests", "Lector.Core.Tests", "Lector.Core.Tests.csproj")));

        var infrastructure = ReadProjectReferences(
            Path.Combine(root, "tests", "Lector.Infrastructure.Tests", "Lector.Infrastructure.Tests.csproj"));
        Assert.Contains("Lector.Infrastructure", infrastructure);
        Assert.Contains("Lector.Core", infrastructure);
        Assert.Contains("Lector.Shared", infrastructure);

        var cli = ReadProjectReferences(
            Path.Combine(root, "tests", "Lector.Cli.Tests", "Lector.Cli.Tests.csproj"));
        Assert.Contains("Lector.Cli", cli);
        Assert.Contains("Lector.Core", cli);
        Assert.Contains("Lector.Shared", cli);

        var app = ReadProjectReferences(
            Path.Combine(root, "tests", "Lector.App.Tests", "Lector.App.Tests.csproj"));
        Assert.Contains("Lector.Core", app);
        Assert.Contains("Lector.Presentation", app);
        Assert.Contains("Lector.Shared", app);
        // Las pruebas de presentación no construyen adaptadores reales.
        Assert.DoesNotContain("Lector.Infrastructure", app);
    }

    /// <summary>Sube desde el directorio de la suite hasta la solución.</summary>
    private static string FindRepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "LectorInteligente.sln")))
                return dir.FullName;
        }

        throw new InvalidOperationException(
            $"No se encontró LectorInteligente.sln partiendo de {AppContext.BaseDirectory}.");
    }

    private static string[] ReadProjectReferences(string csprojPath) =>
        ReadItems(csprojPath, "ProjectReference")
            .Select(path => Path.GetFileNameWithoutExtension(path.Replace('\\', '/')))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

    private static string[] ReadPackageReferences(string csprojPath) =>
        ReadItems(csprojPath, "PackageReference")
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

    private static string[] ReadItems(string csprojPath, string itemName)
    {
        Assert.True(File.Exists(csprojPath), $"No existe el proyecto: {csprojPath}");

        return XDocument.Load(csprojPath).Descendants()
            .Where(element => element.Name.LocalName == itemName)
            .Select(element => (string?)element.Attribute("Include"))
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .ToArray();
    }
}
