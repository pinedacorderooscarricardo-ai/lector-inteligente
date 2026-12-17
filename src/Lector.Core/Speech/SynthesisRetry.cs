using Lector.Core.Abstractions;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Core.Speech;

/// <summary>
/// Reintentos de síntesis de un fragmento sobre la <see cref="RetryPolicy"/> común.
/// Si se agotan los intentos o la operación se cancela, devuelve <see langword="null"/>.
/// </summary>
internal sealed class SynthesisRetry
{
    private readonly int _maxRetries;
    private readonly Action<SpeechError> _reportError;
    private readonly ISpeechEngine _engine;

    public SynthesisRetry(ISpeechEngine engine, int maxRetries, Action<SpeechError> reportError)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _maxRetries = maxRetries;
        _reportError = reportError ?? throw new ArgumentNullException(nameof(reportError));
    }

    public async Task<Stream?> SynthesizeAsync(SpeechRequest request, int fragment,
        CancellationToken ct = default)
    {
        var (ok, audio) = await RetryPolicy.TryAsync(_maxRetries,
            token => _engine.SynthesizeAsync(request, token),
            (attempt, ex) => _reportError(new SpeechError(_engine.Id,
                $"Error al sintetizar el fragmento {fragment + 1}: {UserFacingErrors.Describe(ex)}",
                attempt < _maxRetries && !RetryPolicy.IsPermanent(ex), ex)),
            ct).ConfigureAwait(false);

        return ok ? audio : null;
    }
}
