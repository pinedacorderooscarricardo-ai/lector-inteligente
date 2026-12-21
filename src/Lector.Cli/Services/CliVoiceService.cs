using Lector.Core.Abstractions;

namespace Lector.Cli.Services;

/// <summary>
/// Listado y selección de voces sobre el catálogo del núcleo
/// (<see cref="IVoiceCatalog"/>): la CLI no crea su propio gestor de voces.
/// </summary>
public sealed class CliVoiceService
{
    private readonly IVoiceCatalog _catalog;
    private readonly Presentation.ICliConsole _console;

    public CliVoiceService(IVoiceCatalog catalog, Presentation.ICliConsole console)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _console = console ?? throw new ArgumentNullException(nameof(console));
    }

    public async Task ListAsync(CliState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        var voices = await _catalog.GetVoicesAsync().ConfigureAwait(false);
        if (voices.Count == 0)
        {
            _console.WriteLine("No hay voces SAPI instaladas en este equipo.");
            return;
        }

        _console.WriteLine("Voces instaladas (SAPI):");
        foreach (var voice in voices)
        {
            _console.WriteLine($"  - {voice.Voice.DisplayName} [{voice.Voice.Gender}]" +
                $"{(voice.Voice.Id == state.VoiceId ? "  <-- activa" : "")} [{voice.State}]");
        }
        _console.WriteLine("Las voces marcadas [RequiresInternet] requieren conexión; " +
            "las [VerifiedOffline] funcionan sin Internet.");
    }

    /// <summary>
    /// Selecciona una voz del catálogo por id, nombre o cultura. La persistencia
    /// entre comandos sigue siendo responsabilidad de <see cref="CliState"/>.
    /// Devuelve false si no hay coincidencia para que el comando pueda fallar.
    /// </summary>
    public async Task<bool> SelectAsync(CliState state, string name)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var voices = await _catalog.GetVoicesAsync().ConfigureAwait(false);
        var match = voices.FirstOrDefault(voice =>
            voice.Voice.Id.Equals(name, StringComparison.OrdinalIgnoreCase) ||
            voice.Voice.Name.Contains(name, StringComparison.OrdinalIgnoreCase) ||
            voice.Voice.Culture.Contains(name, StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            _console.Error.WriteLine($"No se encontró la voz '{name}'. Usa 'voces' para listarlas.");
            return false;
        }

        await _catalog.SelectAvailableAsync(match, requireVerified: false, persist: false)
            .ConfigureAwait(false);
        state.VoiceId = match.Voice.Id;
        _console.WriteLine($"Voz seleccionada: {match.Voice.DisplayName}");
        return true;
    }
}
