using Lector.Core.Abstractions;
using Lector.Infrastructure.Documents;
using Lector.Shared.Models;

namespace Lector.Infrastructure.Adapters;

/// <summary>Adaptador del importador estático al contrato de aplicación.</summary>
public sealed class DocumentImportAdapter : IDocumentImportService
{
    private readonly IDiagnosticsSink _diagnostics;

    public DocumentImportAdapter(IDiagnosticsSink? diagnostics = null) =>
        _diagnostics = diagnostics ?? NullDiagnosticsSink.Instance;

    public bool IsSupported(string path) => DocumentImporter.IsSupported(path);

    public async Task<ImportedDocument> ImportAsync(string path, CancellationToken ct = default)
    {
        try
        {
            return await DocumentImporter.ImportAsync(path, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Solo el nombre del archivo: el contenido del usuario no va al registro.
            try
            {
                _diagnostics.Log(DiagnosticLevel.Warning, nameof(DocumentImportAdapter),
                    $"No se pudo importar '{Path.GetFileName(path)}'.", ex);
            }
            catch { /* un destino de diagnóstico no enmascara el error real */ }
            throw;
        }
    }
}
