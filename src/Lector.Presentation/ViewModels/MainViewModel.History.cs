using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Lector.Core.Abstractions;
using Lector.Core.Reading;
using Lector.Presentation.Coordination;
using Lector.Presentation.Input;
using Lector.Presentation.Platform;
using Lector.Shared.Enums;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Presentation.ViewModels;

public sealed partial class MainViewModel
{
    public ObservableCollection<ReadingHistoryEntry> HistoryEntries { get; } = new();

    public bool HasHistory => HistoryEntries.Count > 0;

    public string HistoryStatus
    {
        get => _historyStatus;
        set => Set(ref _historyStatus, value);
    }

    private void LoadHistory()
    {
        HistoryEntries.Clear();
        if (_history is null)
            return;

        foreach (var entry in _history.GetRecent())
            HistoryEntries.Add(entry);

        OnPropertyChanged(nameof(HasHistory));
    }

    /// <summary>Registra un documento importado al frente del historial (sin contenido: solo su ruta).</summary>
    private void RecordHistory(ImportedDocument document)
    {
        if (_history is null || string.IsNullOrWhiteSpace(document.Path))
            return;

        try
        {
            _history.Add(new ReadingHistoryEntry(
                Guid.NewGuid().ToString("N"), document.Title, document.Path,
                document.Format, document.IsCode, DateTimeOffset.UtcNow.UtcTicks));
            LoadHistory();
        }
        catch (Exception ex)
        {
            HistoryStatus = $"No se pudo registrar en el historial: {UserFacingErrors.Describe(ex)}";
        }
    }

    /// <summary>
    /// Reimporta el documento de una entrada y lo deja en el editor. Devuelve
    /// <c>true</c> si se aplicó (la página puede navegar a Leer); el fallo va a
    /// <see cref="ImportError"/>/<see cref="HistoryStatus"/>, no se silencia.
    /// </summary>
    public async Task<bool> OpenHistoryEntryAsync(ReadingHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ImportError = string.Empty;
        var result = await _documentImport.ImportPathAsync(entry.SourcePath, _lifetimeCts.Token);
        if (result.Document is not { } document)
        {
            if (result.Error is not null)
            {
                ImportError = result.Error;
                HistoryStatus = result.Error;
                Status = result.Error;
            }
            return false;
        }

        ApplyImported(document);
        return true;
    }

    public void DeleteHistoryEntry(ReadingHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_history is null)
            return;

        try
        {
            _history.Delete(entry.Id);
            LoadHistory();
        }
        catch (Exception ex)
        {
            HistoryStatus = $"No se pudo eliminar del historial: {UserFacingErrors.Describe(ex)}";
        }
    }

    public void ClearHistory()
    {
        if (_history is null)
            return;

        try
        {
            _history.Clear();
            LoadHistory();
            HistoryStatus = "Historial limpiado";
        }
        catch (Exception ex)
        {
            HistoryStatus = $"No se pudo limpiar el historial: {UserFacingErrors.Describe(ex)}";
        }
    }
}
