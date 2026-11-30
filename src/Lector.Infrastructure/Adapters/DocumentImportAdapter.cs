using Lector.Core.Abstractions;
using Lector.Infrastructure.Documents;
using Lector.Shared.Models;

namespace Lector.Infrastructure.Adapters;

/// <summary>Adaptador del importador estático al contrato de aplicación.</summary>
public sealed class DocumentImportAdapter : IDocumentImportService
{
    public bool IsSupported(string path) => DocumentImporter.IsSupported(path);

    public Task<ImportedDocument> ImportAsync(string path, CancellationToken ct = default) =>
        DocumentImporter.ImportAsync(path, ct);
}
