using Lector.Core.Abstractions;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Presentation.Coordination;

/// <summary>Resultado de pegar: texto nuevo (posiblemente recortado) o «sin cambios».</summary>
public sealed record PasteOutcome(string? Text, string? Status)
{
    public static readonly PasteOutcome Unchanged = new(null, null);
}

/// <summary>Resultado de importar: documento, cancelación del selector o error visible.</summary>
public sealed record ImportOutcome(ImportedDocument? Document, string? Error)
{
    public static readonly ImportOutcome Cancelled = new(null, null);

    public static ImportOutcome Success(ImportedDocument document) => new(document, null);

    public static ImportOutcome Failure(string error) => new(null, error);
}

/// <summary>
/// Pegado e importación de documentos: aplica el tope del portapapeles y traduce
/// cualquier fallo del importador a un mensaje que la pantalla pueda mostrar.
/// </summary>
public sealed class DocumentImportCoordinator
{
    /// <summary>
    /// Tope del pegado manual: el portapapeles puede contener MBs que el Editor
    /// debe componer antes de sonar. Los documentos importados tienen sus propios
    /// límites en el importador.
    /// </summary>
    public const int MaxPastedLength = 5_000_000;

    private readonly IDocumentImportService _documents;
    private readonly Func<Task<string?>> _pickFile;
    private readonly Func<Task<string?>> _pasteText;

    // Pegar e importar comparten compuerta y secuencia: si el usuario pide una
    // segunda operación mientras la primera espera al portapapeles o al selector,
    // el resultado de la primera es obsoleto y se descarta en vez de pisar el
    // texto más nuevo. Sin Dispose: solo WaitAsync y vida de singleton.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sequenceSync = new();
    private long _latestSequence;

    public DocumentImportCoordinator(IDocumentImportService documents,
        Func<Task<string?>> pickFile, Func<Task<string?>> pasteText)
    {
        _documents = documents ?? throw new ArgumentNullException(nameof(documents));
        _pickFile = pickFile ?? throw new ArgumentNullException(nameof(pickFile));
        _pasteText = pasteText ?? throw new ArgumentNullException(nameof(pasteText));
    }

    public async Task<PasteOutcome> PasteAsync(CancellationToken ct = default)
    {
        var sequence = NextSequence();
        await _gate.WaitAsync(ct);
        try
        {
            // WaitAsync(ct) abandona la espera sin cancelar el portapapeles: si el
            // token se cancela, el resultado tardío simplemente no se aplica.
            var text = await _pasteText().WaitAsync(ct);
            if (sequence != LatestSequence() || string.IsNullOrWhiteSpace(text))
                return PasteOutcome.Unchanged;

            return text.Length > MaxPastedLength
                ? new PasteOutcome(text[..MaxPastedLength],
                    $"El texto pegado supera los {MaxPastedLength:N0} caracteres y se ha recortado.")
                : new PasteOutcome(text, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ImportOutcome> ImportAsync(CancellationToken ct = default)
    {
        var sequence = NextSequence();
        await _gate.WaitAsync(ct);
        try
        {
            var path = await _pickFile().WaitAsync(ct);
            if (path is null || sequence != LatestSequence())
                return ImportOutcome.Cancelled;

            var document = await _documents.ImportAsync(path, ct);
            if (sequence != LatestSequence())
                return ImportOutcome.Cancelled;

            return ImportOutcome.Success(document);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ImportOutcome.Failure($"No se pudo importar: {UserFacingErrors.Describe(ex)}");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Importa un documento ya elegido (p. ej. desde el historial), sin pasar por
    /// el selector de archivos. Comparte compuerta y secuencia con
    /// <see cref="ImportAsync"/>: un resultado obsoleto se descarta igual.
    /// </summary>
    public async Task<ImportOutcome> ImportPathAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var sequence = NextSequence();
        await _gate.WaitAsync(ct);
        try
        {
            var document = await _documents.ImportAsync(path, ct);
            if (sequence != LatestSequence())
                return ImportOutcome.Cancelled;

            return ImportOutcome.Success(document);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ImportOutcome.Failure($"No se pudo importar: {UserFacingErrors.Describe(ex)}");
        }
        finally
        {
            _gate.Release();
        }
    }

    private long NextSequence()
    {
        lock (_sequenceSync)
            return ++_latestSequence;
    }

    private long LatestSequence()
    {
        lock (_sequenceSync)
            return _latestSequence;
    }
}
