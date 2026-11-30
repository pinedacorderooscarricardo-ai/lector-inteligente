using Lector.Core.Abstractions;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Core.Speech;

/// <summary>
/// Política de reintentos de síntesis de un fragmento. Extraída del reproductor
/// continuo para poder probarla sin montar una sesión de reproducción completa.
/// El comportamiento es el mismo: reintentos acotados, backoff lineal corto y
/// cancelación cooperativa; si se agotan, devuelve <see langword="null"/>.
/// </summary>
internal sealed class SynthesisRetry
{
    private readonly ISpeechEngine _engine;
    private readonly int _maxRetries;
    private readonly Action<SpeechError> _reportError;

    public SynthesisRetry(ISpeechEngine engine, int maxRetries, Action<SpeechError> reportError)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _maxRetries = maxRetries;
        _reportError = reportError ?? throw new ArgumentNullException(nameof(reportError));
    }

    public async Task<Stream?> SynthesizeAsync(SpeechRequest request, int fragment,
        long generation, CancellationToken ct = default)
    {
        for (var attempt = 0; attempt <= _maxRetries; attempt++)
        {
            try
            {
                return await _engine.SynthesizeAsync(request, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Toda cancelación es terminal, venga o no del token del llamador:
                // reintentarla con backoff solo retrasa la cancelación y ensucia
                // los informes de error con una cancelación ajena.
                return null;
            }
            catch (Exception ex)
            {
                _reportError(new SpeechError(_engine.Id,
                    $"Error al sintetizar el fragmento {fragment + 1} (lectura {generation}): {UserFacingErrors.Describe(ex)}",
                    attempt < _maxRetries, ex));

                if (attempt == _maxRetries)
                    return null;

                await Task.Delay(TimeSpan.FromMilliseconds(50 * (attempt + 1)), ct).ConfigureAwait(false);
            }
        }
        return null;
    }
}
