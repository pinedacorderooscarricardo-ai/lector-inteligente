using System.Collections.Concurrent;
using Lector.Core.Abstractions;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Infrastructure.Voice;

/// <summary>
/// Registro de motores de voz compatibles. Sustituir una instancia con el mismo
/// identificador invalida la verificación cacheada de ese motor.
/// </summary>
internal sealed class VoiceEngineRegistry
{
    private readonly ConcurrentDictionary<string, ISpeechEngine> _engines = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _stateGate = new();
    private readonly Action<string> _invalidateVerification;
    private readonly Action<SpeechError> _reportError;

    public VoiceEngineRegistry(Action<string> invalidateVerification, Action<SpeechError> reportError)
    {
        _invalidateVerification = invalidateVerification
            ?? throw new ArgumentNullException(nameof(invalidateVerification));
        _reportError = reportError ?? throw new ArgumentNullException(nameof(reportError));
    }

    public int Count => _engines.Count;

    public bool HasAny => !_engines.IsEmpty;

    public IReadOnlyList<string> Ids => _engines.Keys.ToArray();

    /// <summary>Instantánea para enumerar sin bloquear registros concurrentes.</summary>
    public KeyValuePair<string, ISpeechEngine>[] Snapshot() => _engines.ToArray();

    public bool TryGet(string engineId, out ISpeechEngine engine) =>
        _engines.TryGetValue(engineId, out engine!);

    /// <summary>
    /// Devuelve <c>true</c> si se ha añadido o sustituido. Sustituir un motor por
    /// otra instancia con el mismo identificador invalida su caché: la nueva
    /// instancia debe verificar sus voces por sí misma.
    /// </summary>
    public bool Register(ISpeechEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        if (string.IsNullOrWhiteSpace(engine.Id))
            throw new ArgumentException("El identificador del motor no puede estar vacío.", nameof(engine));

        lock (_stateGate)
        {
            if (_engines.TryGetValue(engine.Id, out var existing))
            {
                if (ReferenceEquals(existing, engine))
                    return false;

                _invalidateVerification(engine.Id);
                _engines[engine.Id] = engine;
                return true;
            }

            _engines[engine.Id] = engine;
            return true;
        }
    }

    /// <summary>Registro en lote: un motor que falla al construirse no impide registrar los demás.</summary>
    public int RegisterMany(IEnumerable<ISpeechEngine> engines)
    {
        ArgumentNullException.ThrowIfNull(engines);
        var registered = 0;
        foreach (var engine in engines)
        {
            try
            {
                if (Register(engine))
                    registered++;
            }
            catch (Exception ex)
            {
                _reportError(new SpeechError("voice-manager",
                    $"No se pudo registrar el motor de voz: {UserFacingErrors.Describe(ex)}", true, ex));
            }
        }
        return registered;
    }

    /// <summary>El punto de composición lo llama al arrancar: sin motores no hay sistema de voces.</summary>
    public void EnsureHasEngines()
    {
        if (HasAny)
            return;

        var error = new SpeechError("voice-manager",
            "No hay motores de voz registrados. La selección de voz no está disponible.", false);
        _reportError(error);
        // NotSupportedException conserva el mensaje redactado en UserFacingErrors.Describe;
        // InvalidOperationException se sustituye por un texto genérico en la CLI.
        throw new NotSupportedException(error.Message);
    }
}
