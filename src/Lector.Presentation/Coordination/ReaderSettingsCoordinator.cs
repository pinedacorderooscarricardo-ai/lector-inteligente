using Lector.Core.Abstractions;
using Lector.Shared.Errors;

namespace Lector.Presentation.Coordination;

/// <summary>Preferencias del lector ya validadas: ningún valor absurdo llega al motor.</summary>
public sealed record ReaderSettings(
    bool CodeModeEnabled,
    bool SymbolsEnabled,
    double ReadingRate,
    double ReadingVolume,
    double ReadingPitch,
    bool OfflineOnly,
    double ReaderZoom,
    string SymbolMode,
    string EmojiMode,
    string NumberMode,
    string CodeReadingMode,
    string ReadingCulture,
    string ProgrammingLanguage);

/// <summary>
/// Carga, valida y persiste las preferencias del lector. Un fallo de escritura no
/// tumba la aplicación: se informa por <see cref="SaveFailed"/> para que la UI lo muestre.
/// </summary>
public sealed class ReaderSettingsCoordinator
{
    /// <summary>Opción que deja la detección de lenguaje en manos del motor.</summary>
    public const string AutomaticLanguage = "Automático";

    private readonly IPreferencesStore _preferences;
    // Serializa las escrituras: el ViewModel guarda en modo fire-and-forget desde
    // los setters (p. ej. un Slider) y sin esta compuerta dos guardados de la
    // misma clave podrían completar fuera de orden y dejar el valor viejo en disco.
    // La compuerta no se libera con Dispose: solo se usa con WaitAsync (sin
    // handle) y el coordinador vive lo mismo que el ViewModel singleton.
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly object _saveSync = new();
    private readonly Dictionary<string, long> _latestByKey = new(StringComparer.Ordinal);
    private long _saveSequence;

    public ReaderSettingsCoordinator(IPreferencesStore preferences)
    {
        _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
    }

    /// <summary>Se dispara desde el hilo del almacén cuando una preferencia no se pudo guardar.</summary>
    public event Action<string>? SaveFailed;

    public ReaderSettings Load(
        IReadOnlyCollection<string> symbolModes,
        IReadOnlyCollection<string> emojiModes,
        IReadOnlyCollection<string> numberModes,
        IReadOnlyCollection<string> codeReadingModes,
        IReadOnlyCollection<string> readingCultures,
        IReadOnlyCollection<string> programmingLanguages)
    {
        ArgumentNullException.ThrowIfNull(symbolModes);
        ArgumentNullException.ThrowIfNull(emojiModes);
        ArgumentNullException.ThrowIfNull(numberModes);
        ArgumentNullException.ThrowIfNull(codeReadingModes);
        ArgumentNullException.ThrowIfNull(readingCultures);
        ArgumentNullException.ThrowIfNull(programmingLanguages);

        return new ReaderSettings(
            CodeModeEnabled: _preferences.Get<bool?>("CodeModeEnabled") ?? false,
            SymbolsEnabled: _preferences.Get<bool?>("SymbolsEnabled") ?? true,
            ReadingRate: ClampReadingRate(_preferences.Get<double?>("ReadingRate") ?? 1.0),
            ReadingVolume: ClampReadingVolume(_preferences.Get<double?>("ReadingVolume") ?? 1.0),
            ReadingPitch: ClampReadingPitch(_preferences.Get<double?>("ReadingPitch") ?? 1.0),
            OfflineOnly: _preferences.Get<bool?>("OfflineVoicesOnly") ?? true,
            ReaderZoom: ClampReaderZoom(_preferences.Get<double?>("ReaderZoom") ?? 1.0),
            SymbolMode: Pick(_preferences.Get<string?>("SymbolMode"), symbolModes, "Interpret"),
            EmojiMode: Pick(_preferences.Get<string?>("EmojiMode"), emojiModes, "Interpret"),
            NumberMode: Pick(_preferences.Get<string?>("NumberMode"), numberModes, "Contextual"),
            CodeReadingMode: Pick(_preferences.Get<string?>("CodeReadingMode"), codeReadingModes, "Natural"),
            ReadingCulture: Pick(_preferences.Get<string?>("ReadingCulture"), readingCultures, "Español"),
            ProgrammingLanguage: Pick(_preferences.Get<string?>("ProgrammingLanguage"),
                programmingLanguages, AutomaticLanguage));
    }

    /// <summary>
    /// Persiste serializado y convierte el fallo en un mensaje accionable. Si llega
    /// un guardado más nuevo de la misma clave mientras este espera su turno, el
    /// intermedio se omite: solo el último valor debe quedar en disco.
    /// </summary>
    public async Task SaveAsync<T>(string key, T value, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        long sequence;
        lock (_saveSync)
        {
            sequence = ++_saveSequence;
            _latestByKey[key] = sequence;
        }

        var gateTaken = false;
        try
        {
            await _saveGate.WaitAsync(ct).ConfigureAwait(false);
            gateTaken = true;

            lock (_saveSync)
            {
                if (_latestByKey.TryGetValue(key, out var latest) && latest != sequence)
                    return;
            }

            await _preferences.SetAsync(key, value, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var message = $"No se pudo guardar la preferencia: {UserFacingErrors.Describe(ex)}";
            try { SaveFailed?.Invoke(message); }
            catch { /* un suscriptor no rompe el guardado en segundo plano */ }
        }
        finally
        {
            if (gateTaken) _saveGate.Release();
        }
    }

    // Rangos únicos de ajuste: los usan tanto la carga inicial como los setters
    // del ViewModel, para que un valor guardado y uno tecleado se validen igual.

    public static double ClampReadingRate(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, 0.1, 5.0) : 1.0;

    public static double ClampReadingVolume(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, 0.0, 1.0) : 1.0;

    public static double ClampReadingPitch(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, 0.0, 2.0) : 1.0;

    public static double ClampReaderZoom(double value) =>
        Math.Round((double.IsFinite(value) ? Math.Clamp(value, 0.8, 2.0) : 1.0) * 10) / 10;

    /// <summary>Solo se acepta un valor guardado que siga existiendo en el selector.</summary>
    private static string Pick(string? value, IReadOnlyCollection<string> available, string fallback) =>
        value is not null && available.Contains(value) ? value : fallback;
}
