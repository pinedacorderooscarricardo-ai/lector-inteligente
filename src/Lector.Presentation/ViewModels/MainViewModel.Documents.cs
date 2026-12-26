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
    /// <summary>Error de importación mostrado junto al campo, no solo en la barra de estado.</summary>
    public string ImportError
    {
        get => _importError;
        private set
        {
            if (!Set(ref _importError, value)) return;
            OnPropertyChanged(nameof(HasImportError));
        }
    }

    public bool HasImportError => !string.IsNullOrWhiteSpace(ImportError);

    /// <summary>Verdadero mientras importa un documento o actualiza el catálogo de voces.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!Set(ref _isBusy, value)) return;
            _importCommand.ChangeCanExecute();
            _refreshVoicesCommand.ChangeCanExecute();
        }
    }

    public string CharacterCountText => $"{Text.Length:N0} caracteres";

    // Caché por versión del texto: los getters enlazados (cabecera, metadatos y
    // estadísticas) se leen en cada pulsación y antes recorrían el documento
    // entero cada uno (comparación, bytes UTF-8 y conteo de palabras).
    private string? _statsText;

    private string? _statsImportedText;

    private string? _statsImportedFileName;

    private int _statsWords;

    private int _statsBytes;

    private bool _statsImportedUnmodified;

    private void EnsureStats()
    {
        var text = Text;
        if (ReferenceEquals(text, _statsText) &&
            ReferenceEquals(_importedText, _statsImportedText) &&
            ReferenceEquals(_importedFileName, _statsImportedFileName))
            return;

        _statsText = text;
        _statsImportedText = _importedText;
        _statsImportedFileName = _importedFileName;
        _statsWords = CountWords(text);
        _statsImportedUnmodified = _importedFileName is not null &&
            string.Equals(text, _importedText, StringComparison.Ordinal);
        _statsBytes = _statsImportedUnmodified ? Encoding.UTF8.GetByteCount(text) : 0;
    }

    /// <summary>Texto del documento importado aún sin editar (mismo criterio que en PlayAsync).</summary>
    private bool IsImportedUnmodified
    {
        get
        {
            EnsureStats();
            return _statsImportedUnmodified;
        }
    }

    /// <summary>Nombre de la cabecera del editor: el archivo importado o el estado del texto libre.</summary>
    public string DocumentHeaderTitle => IsImportedUnmodified
        ? _importedFileName!
        : string.IsNullOrWhiteSpace(Text) ? "Pega tu texto o código" : "Texto sin guardar";

    /// <summary>Tamaño y tipo del documento importado; sin importar, el conteo de caracteres.</summary>
    public string DocumentHeaderMeta
    {
        get
        {
            EnsureStats();
            return _statsImportedUnmodified
                ? $"{FormatBytes(_statsBytes)} • {ImportedFormatLabel}"
                : CharacterCountText;
        }
    }

    private string ImportedFormatLabel => _importedFormat switch
    {
        "txt" or "md" or "markdown" or "log" => "Texto plano",
        "docx" => "Microsoft Word",
        "pdf" => "PDF",
        "epub" => "EPUB",
        "rtf" => "RTF",
        var other => _importedIsCode ? "Código fuente" : other.ToUpperInvariant(),
    };

    private static string FormatBytes(int bytes) =>
        bytes < 1024 ? $"{bytes} B" : $"{bytes / 1024d:0.0} KB";

    /// <summary>Estadística del pie del editor: palabras y caracteres reales del texto.</summary>
    public string DocumentStatsText
    {
        get
        {
            EnsureStats();
            var wordText = _statsWords == 1 ? "1 palabra" : $"{_statsWords:N0} palabras";
            return $"{wordText} • {Text.Length:N0} caracteres";
        }
    }

    private static int CountWords(string text)
    {
        var count = 0;
        var inWord = false;
        foreach (var ch in text.AsSpan())
        {
            if (char.IsWhiteSpace(ch))
                inWord = false;
            else if (!inWord)
            {
                inWord = true;
                count++;
            }
        }
        return count;
    }

    private void ClearText()
    {
        Text = string.Empty;
        Status = "Texto limpiado";
    }

    private async Task PasteAsync()
    {
        var result = await _documentImport.PasteAsync(_lifetimeCts.Token);
        if (result.Text is null)
            return;

        Text = result.Text;
        if (result.Status is not null)
            Status = result.Status;
    }

    private async Task ImportAsync()
    {
        ImportError = string.Empty;
        var result = await _documentImport.ImportAsync(_lifetimeCts.Token);
        if (result.Document is not { } document)
        {
            if (result.Error is not null)
            {
                ImportError = result.Error;
                Status = result.Error;
            }
            return;
        }

        ApplyImported(document);
    }

    /// <summary>Deja un documento importado en el editor y lo registra en el historial.</summary>
    private void ApplyImported(ImportedDocument document)
    {
        Text = document.Content;
        _importedText = document.Content;
        _importedFileName = document.Title;
        _importedFormat = document.Format.ToLowerInvariant();
        _importedIsCode = document.IsCode;
        // Text ya notificó la cabecera antes de fijar estos campos: repetirla.
        OnPropertyChanged(nameof(DocumentHeaderTitle));
        OnPropertyChanged(nameof(DocumentHeaderMeta));
        // El modo código se muestra según el documento, pero sin persistir:
        // importar un .txt no debe apagar para siempre el modo que el
        // usuario tenía activado (el setter de CodeModeEnabled guarda).
        _codeModeEnabled = document.IsCode;
        OnPropertyChanged(nameof(CodeModeEnabled));
        ImportError = string.Empty;
        Status = $"Importado: {document.Title}";
        RecordHistory(document);
    }
}
