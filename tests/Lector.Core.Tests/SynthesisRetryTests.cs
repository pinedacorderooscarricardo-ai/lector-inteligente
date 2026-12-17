using Lector.Core.Speech;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

public class SynthesisRetryTests
{
    [Fact]
    public async Task ReturnsAudioOnFirstAttempt()
    {
        var engine = new CountingEngine();
        var errors = new List<SpeechError>();
        var retry = new SynthesisRetry(engine, 2, errors.Add);

        var audio = await retry.SynthesizeAsync(new SpeechRequest("hola"), 0);

        Assert.NotNull(audio);
        Assert.Equal(1, engine.Attempts);
        Assert.Empty(errors);
    }

    [Fact]
    public async Task RetriesAfterFailuresAndReportsRecoverableErrors()
    {
        var engine = new CountingEngine { FailuresRemaining = 2 };
        var errors = new List<SpeechError>();
        var retry = new SynthesisRetry(engine, 2, errors.Add);

        var audio = await retry.SynthesizeAsync(new SpeechRequest("hola"), 0);

        Assert.NotNull(audio);
        Assert.Equal(3, engine.Attempts);
        Assert.Equal(2, errors.Count);
        Assert.All(errors, e => Assert.True(e.IsRecoverable));
        Assert.All(errors, e => Assert.Contains("Error al sintetizar el fragmento 1", e.Message));
    }

    [Fact]
    public async Task ExhaustedRetriesReturnNullAndLastErrorIsTerminal()
    {
        var engine = new CountingEngine { FailuresRemaining = 3 };
        var errors = new List<SpeechError>();
        var retry = new SynthesisRetry(engine, 2, errors.Add);

        var audio = await retry.SynthesizeAsync(new SpeechRequest("hola"), 2);

        Assert.Null(audio);
        Assert.Equal(3, engine.Attempts);
        Assert.Equal(3, errors.Count);
        Assert.False(errors[^1].IsRecoverable);
        // El número de generación es un detalle interno: no debe filtrarse al usuario.
        Assert.DoesNotContain("lectura", errors[^1].Message);
        Assert.Contains("fragmento 3", errors[^1].Message);
    }

    [Fact]
    public async Task CancellationDoesNotRetryOrReport()
    {
        var engine = new CountingEngine();
        var errors = new List<SpeechError>();
        var retry = new SynthesisRetry(engine, 2, errors.Add);
        using var cts = new System.Threading.CancellationTokenSource();
        cts.Cancel();

        var audio = await retry.SynthesizeAsync(new SpeechRequest("hola"), 0, cts.Token);

        Assert.Null(audio);
        Assert.Equal(0, engine.Attempts);
        Assert.Empty(errors);
    }

    // Regresión: una cancelación ajena al token del llamador entraba por el
    // catch(Exception) genérico y se reintentaba con backoff. Ahora es terminal
    // sin reintentos, pero sí se reporta (antes se perdía el fragmento en silencio).
    [Fact]
    public async Task UnrelatedCancellationIsTerminalWithoutRetryButReported()
    {
        using var unrelated = new System.Threading.CancellationTokenSource();
        unrelated.Cancel();
        var engine = new CountingEngine
        {
            SynthesizeException = new OperationCanceledException("cancelación del motor", unrelated.Token)
        };
        var errors = new List<SpeechError>();
        var retry = new SynthesisRetry(engine, 3, errors.Add);
        using var caller = new System.Threading.CancellationTokenSource();

        var audio = await retry.SynthesizeAsync(new SpeechRequest("hola"), 0, caller.Token);

        Assert.Null(audio);
        Assert.Equal(1, engine.Attempts);
        Assert.Single(errors);
        Assert.False(caller.IsCancellationRequested);
    }

    // Regresión (PROMPT 3): un fallo permanente no se reintenta — repetir la
    // misma petición inválida no lo arregla y solo retrasa el error terminal.
    [Fact]
    public async Task PermanentArgumentErrorIsNotRetriedAndIsTerminal()
    {
        var engine = new CountingEngine
        {
            SynthesizeException = new ArgumentException("ritmo fuera de rango")
        };
        var errors = new List<SpeechError>();
        var retry = new SynthesisRetry(engine, 3, errors.Add);

        var audio = await retry.SynthesizeAsync(new SpeechRequest("hola"), 0);

        Assert.Null(audio);
        Assert.Equal(1, engine.Attempts);
        Assert.Single(errors);
        Assert.False(errors[0].IsRecoverable);
    }

    [Fact]
    public async Task PermanentPlatformNotSupportedIsNotRetriedAndIsTerminal()
    {
        var engine = new CountingEngine
        {
            SynthesizeException = new PlatformNotSupportedException("sin adaptador nativo")
        };
        var errors = new List<SpeechError>();
        var retry = new SynthesisRetry(engine, 3, errors.Add);

        var audio = await retry.SynthesizeAsync(new SpeechRequest("hola"), 0);

        Assert.Null(audio);
        Assert.Equal(1, engine.Attempts);
        Assert.Single(errors);
        Assert.False(errors[0].IsRecoverable);
    }

    // Regresión (PROMPT 3): si el llamador cancela durante el backoff entre
    // intentos, el resultado es el mismo contrato que cancelar en síntesis —
    // null silencioso, sin más intentos — y no una OCE que escapa.
    [Fact]
    public async Task CallerCancellationDuringBackoffReturnsNullWithoutMoreAttempts()
    {
        using var caller = new System.Threading.CancellationTokenSource();
        var engine = new CountingEngine
        {
            SynthesizeException = new InvalidOperationException("fallo transitorio"),
            OnAttempt = () => caller.Cancel()
        };
        var errors = new List<SpeechError>();
        var retry = new SynthesisRetry(engine, 3, errors.Add);

        var audio = await retry.SynthesizeAsync(new SpeechRequest("hola"), 0, caller.Token);

        Assert.Null(audio);
        Assert.Equal(1, engine.Attempts);
        Assert.Single(errors);
    }

#pragma warning disable CS0067 // eventos exigidos por ISpeechEngine y no consumidos
    private sealed class CountingEngine : Lector.Core.Abstractions.ISpeechEngine
    {
        public int Attempts;
        public int FailuresRemaining;
        public Exception? SynthesizeException;
        public Action? OnAttempt;
        public string Id => "fake";
        public string DisplayName => "Motor de prueba";
        public string Platform => "Prueba";
        public bool RequiresInternet => false;
        public string? CurrentVoiceId => null;

        public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SpeechVoice>>(Array.Empty<SpeechVoice>());
        public Task SelectVoiceAsync(string voiceId, CancellationToken ct = default) => Task.CompletedTask;

        public Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref Attempts);
            OnAttempt?.Invoke();
            if (SynthesizeException is not null)
                throw SynthesizeException;
            if (FailuresRemaining > 0)
            {
                Interlocked.Decrement(ref FailuresRemaining);
                throw new InvalidOperationException("Fallo simulado.");
            }
            return Task.FromResult<Stream>(new MemoryStream(new byte[] { 1 }));
        }

        public Task SpeakAsync(SpeechRequest request, CancellationToken ct = default) => Task.CompletedTask;
        public void SetRate(double rate) { }
        public void SetVolume(double volume) { }
        public void SetPitch(double pitch) { }
        public void Stop() { }
        public event EventHandler<SpeechProgress>? ProgressChanged;
        public event EventHandler<SpeechError>? ErrorOccurred;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
#pragma warning restore CS0067
}
