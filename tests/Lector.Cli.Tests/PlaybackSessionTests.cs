using Lector.Cli;
using Lector.Core.Abstractions;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Cli.Tests;

/// <summary>
/// La sesión de consola traduce los estados del reproductor a mensajes y conserva la
/// garantía de no dejar audio sonando cuando vence el tiempo máximo.
/// </summary>
public class PlaybackSessionTests
{
    [Fact]
    public async Task PlayAsync_Completed_ReportsDoneAndUnsubscribes()
    {
        var playback = new FakePlayback();
        playback.OnPlay = (_, _) =>
        {
            playback.Raise(new PlaybackStatus(PlaybackState.Playing, 1, 3, 0.33, "hola"));
            playback.Raise(new PlaybackStatus(PlaybackState.Completed, 3, 3, 1, "hola"));
            return Task.CompletedTask;
        };
        var output = new StringWriter();
        var session = new PlaybackSession(playback, output, TimeSpan.FromSeconds(5));

        var result = await session.PlayAsync(new PlaybackRequest("hola"));

        Assert.Equal(PlaybackState.Completed, result.FinalState);
        Assert.Equal(PlaybackCompletionReason.Completed, result.Reason);
        Assert.Contains("[lectura terminada]", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, playback.StatusSubscribers);
    }

    [Fact]
    public async Task PlayAsync_IgnoresStopBeforeStart_AndReportsTheRealFinalState()
    {
        var playback = new FakePlayback();
        playback.OnPlay = (_, _) =>
        {
            // El motor limpia la sesión anterior antes de arrancar: ese Stopped
            // no puede darse por terminado.
            playback.Raise(new PlaybackStatus(PlaybackState.Stopped, 0, 0, 0, null));
            playback.Raise(new PlaybackStatus(PlaybackState.Preparing, 0, 2, 0, null));
            playback.Raise(new PlaybackStatus(PlaybackState.Failed, 0, 2, 0, null, "sin voz"));
            return Task.CompletedTask;
        };
        var output = new StringWriter();
        var session = new PlaybackSession(playback, output, TimeSpan.FromSeconds(5));

        var result = await session.PlayAsync(new PlaybackRequest("hola"));

        Assert.Equal(PlaybackState.Failed, result.FinalState);
        Assert.Equal(PlaybackCompletionReason.Failed, result.Reason);
        Assert.Contains("finalizada: Failed", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, playback.StatusSubscribers);
    }

    [Fact]
    public async Task PlayAsync_Error_IsTreatedAsFinalState()
    {
        // Error es el equivalente semántico de Failed: la sesión debe cerrarse igual.
        var playback = new FakePlayback();
        playback.OnPlay = (_, _) =>
        {
            playback.Raise(new PlaybackStatus(PlaybackState.Preparing, 0, 2, 0, null));
            playback.Raise(new PlaybackStatus(PlaybackState.Error, 0, 2, 0, null, "fallo del motor"));
            return Task.CompletedTask;
        };
        var output = new StringWriter();
        var session = new PlaybackSession(playback, output, TimeSpan.FromSeconds(5));

        var result = await session.PlayAsync(new PlaybackRequest("hola"));

        Assert.Equal(PlaybackState.Error, result.FinalState);
        Assert.Equal(PlaybackCompletionReason.Failed, result.Reason);
        Assert.Contains("finalizada: Error", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, playback.StatusSubscribers);
    }

    [Fact]
    public async Task PlayAsync_BufferingCountsAsStarted_AndCompletedIsAccepted()
    {
        // Un motor con síntesis lenta puede mostrar Buffering antes que
        // Playing: ese arranque real debe contar, no descartar el Completed
        // siguiente hasta el timeout.
        var playback = new FakePlayback();
        playback.OnPlay = (_, _) =>
        {
            playback.Raise(new PlaybackStatus(PlaybackState.Stopped, 0, 0, 0, null));
            playback.Raise(new PlaybackStatus(PlaybackState.Buffering, 0, 2, 0, null));
            playback.Raise(new PlaybackStatus(PlaybackState.Completed, 2, 2, 1, "hola"));
            return Task.CompletedTask;
        };
        var output = new StringWriter();
        var session = new PlaybackSession(playback, output, TimeSpan.FromSeconds(5));

        var result = await session.PlayAsync(new PlaybackRequest("hola"));

        Assert.Equal(PlaybackState.Completed, result.FinalState);
        Assert.Equal(PlaybackCompletionReason.Completed, result.Reason);
        Assert.Contains("[lectura terminada]", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, playback.StatusSubscribers);
    }

    [Fact]
    public async Task PlayAsync_StaleGenerationTerminal_IsIgnored()
    {
        // Un terminal tardío de la sesión anterior llega ya empezada la nueva
        // (started=true): su generación menor debe descartarlo, no cerrar esta
        // sesión con el resultado viejo. El Failed es de la generación 1; el
        // Completed de la 2 es el real.
        var playback = new FakePlayback();
        playback.OnPlay = (_, _) =>
        {
            playback.Raise(new PlaybackStatus(PlaybackState.Playing, 0, 2, 0, "hola", SessionGeneration: 2));
            playback.Raise(new PlaybackStatus(PlaybackState.Failed, 0, 2, 0, null, "error viejo", SessionGeneration: 1));
            playback.Raise(new PlaybackStatus(PlaybackState.Completed, 2, 2, 1, "hola", SessionGeneration: 2));
            return Task.CompletedTask;
        };
        var output = new StringWriter();
        var session = new PlaybackSession(playback, output, TimeSpan.FromSeconds(5));

        var result = await session.PlayAsync(new PlaybackRequest("hola"));

        Assert.Equal(PlaybackState.Completed, result.FinalState);
        Assert.Equal(PlaybackCompletionReason.Completed, result.Reason);
        Assert.Contains("[lectura terminada]", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, playback.StatusSubscribers);
    }

    [Fact]
    public async Task PlayAsync_WithEmptyText_ReturnsIdleWithoutWaitingForTimeout()
    {
        // Sin fragmentos el motor solo publica Idle y no arranca nada: la
        // sesión debe devolver el control enseguida, no al vencer el timeout.
        var playback = new FakePlayback();
        var output = new StringWriter();
        var session = new PlaybackSession(playback, output, TimeSpan.FromSeconds(30));

        var result = await session.PlayAsync(new PlaybackRequest(""));

        Assert.Equal(PlaybackState.Idle, result.FinalState);
        Assert.Equal(PlaybackCompletionReason.Idle, result.Reason);
        Assert.Contains("Idle", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, playback.StopCalls);
        Assert.Equal(0, playback.StatusSubscribers);
    }

    [Fact]
    public async Task PlayAsync_OnTimeout_StopsPlaybackAndReportsTimeout()
    {
        var playback = new FakePlayback();
        var output = new StringWriter();
        var session = new PlaybackSession(playback, output, TimeSpan.FromMilliseconds(100));

        var result = await session.PlayAsync(new PlaybackRequest("hola"));

        Assert.Equal(PlaybackState.Stopped, result.FinalState);
        Assert.Equal(PlaybackCompletionReason.TimedOut, result.Reason);
        Assert.True(result.IsTimedOut);
        Assert.Equal(1, playback.StopCalls);
        Assert.Contains("[lectura detenida: se superó el tiempo máximo]", output.ToString(),
            StringComparison.Ordinal);
        Assert.DoesNotContain("[lectura terminada]", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, playback.StatusSubscribers);
    }

    [Fact]
    public async Task PlayAsync_OnCancellation_IsDistinctFromTimeout()
    {
        var playback = new FakePlayback();
        var output = new StringWriter();
        var session = new PlaybackSession(playback, output, TimeSpan.FromSeconds(5));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        var result = await session.PlayAsync(new PlaybackRequest("hola"), cancel.Token);

        Assert.Equal(PlaybackState.Stopped, result.FinalState);
        Assert.Equal(PlaybackCompletionReason.Cancelled, result.Reason);
        Assert.False(result.IsTimedOut);
        Assert.Contains("[lectura cancelada]", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, playback.StopCalls);
        Assert.Equal(0, playback.StatusSubscribers);
    }

    [Fact]
    public async Task PlayAsync_OnManualStop_ReportsStoppedByUserNotCompleted()
    {
        var playback = new FakePlayback();
        playback.OnPlay = (_, _) =>
        {
            playback.Raise(new PlaybackStatus(PlaybackState.Playing, 0, 2, 0, "hola"));
            playback.Raise(new PlaybackStatus(PlaybackState.Stopped, 0, 2, 0, null));
            return Task.CompletedTask;
        };
        var output = new StringWriter();
        var session = new PlaybackSession(playback, output, TimeSpan.FromSeconds(5));

        var result = await session.PlayAsync(new PlaybackRequest("hola"));

        Assert.Equal(PlaybackState.Stopped, result.FinalState);
        Assert.Equal(PlaybackCompletionReason.StoppedByUser, result.Reason);
        Assert.Contains("[lectura finalizada: Stopped]", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("[lectura terminada]", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, playback.StatusSubscribers);
    }

    [Fact]
    public async Task PlayAsync_WhenPlayThrows_UnsubscribesStatusHandler()
    {
        var playback = new FakePlayback
        {
            OnPlay = (_, _) => Task.FromException(new InvalidOperationException("fallo de motor"))
        };
        var session = new PlaybackSession(playback, new StringWriter(), TimeSpan.FromSeconds(5));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            session.PlayAsync(new PlaybackRequest("hola")));

        Assert.Equal(0, playback.StatusSubscribers);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void PlaybackSession_RejectsNonPositiveTimeout(double totalSeconds)
    {
        var playback = new FakePlayback();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new PlaybackSession(playback, new StringWriter(), TimeSpan.FromSeconds(totalSeconds)));
    }

    [Fact]
    public void ResolveTimeout_UsesDocumentedDefaultWhenUnset()
    {
        Assert.Equal(TimeSpan.FromMinutes(30), PlaybackSession.DefaultTimeout);
        Assert.Equal(PlaybackSession.DefaultTimeout, PlaybackSession.ResolveTimeout(null));
        Assert.Equal(PlaybackSession.DefaultTimeout, PlaybackSession.ResolveTimeout("   "));
    }

    [Fact]
    public void ResolveTimeout_AcceptsPositiveMinutes()
    {
        Assert.Equal(TimeSpan.FromMinutes(2), PlaybackSession.ResolveTimeout("2"));
        Assert.Equal(TimeSpan.FromSeconds(90), PlaybackSession.ResolveTimeout("1.5"));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("abc")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("1e-20")]
    [InlineData("99999999999999999999")]
    public void ResolveTimeout_RejectsInvalidValuesInsteadOfBecomingNoLimit(string configured)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PlaybackSession.ResolveTimeout(configured));
    }

    [Fact]
    public async Task PlayAsync_StaleStartOfPreviousSession_DoesNotCloseTheNewOne()
    {
        // La sesión anterior (generación 5) aún desenrolla eventos cuando la
        // nueva se suscribe: su Playing+Stopped no pueden darse por el arranque
        // y el final de ESTA lectura.
        var playback = new FakePlayback
        {
            CurrentStatus = new PlaybackStatus(PlaybackState.Stopped, 0, 0, 0, null, SessionGeneration: 5)
        };
        playback.OnPlay = (_, _) =>
        {
            playback.Raise(new PlaybackStatus(PlaybackState.Playing, 0, 2, 0, "viejo", SessionGeneration: 5));
            playback.Raise(new PlaybackStatus(PlaybackState.Stopped, 0, 2, 0, null, SessionGeneration: 5));
            playback.Raise(new PlaybackStatus(PlaybackState.Playing, 0, 2, 0, "hola", SessionGeneration: 6));
            playback.Raise(new PlaybackStatus(PlaybackState.Completed, 2, 2, 1, "hola", SessionGeneration: 6));
            return Task.CompletedTask;
        };
        var output = new StringWriter();
        var session = new PlaybackSession(playback, output, TimeSpan.FromSeconds(5));

        var result = await session.PlayAsync(new PlaybackRequest("hola"));

        Assert.Equal(PlaybackState.Completed, result.FinalState);
        Assert.Equal(PlaybackCompletionReason.Completed, result.Reason);
        Assert.Contains("[lectura terminada]", output.ToString(), StringComparison.Ordinal);
    }

    private sealed class FakePlayback : ISpeechPlaybackEngine
    {
        private EventHandler<PlaybackStatus>? _statusChanged;

        public Func<PlaybackRequest, CancellationToken, Task>? OnPlay { get; set; }
        public int StopCalls { get; private set; }
        public int StatusSubscribers => _statusChanged?.GetInvocationList().Length ?? 0;

        public PlaybackState State => PlaybackState.Idle;

        public PlaybackStatus CurrentStatus { get; set; } = new(PlaybackState.Idle, 0, 0, 0, null);

        public event EventHandler<PlaybackStatus>? StatusChanged
        {
            add => _statusChanged += value;
            remove => _statusChanged -= value;
        }

        public event EventHandler<SpeechError>? ErrorOccurred { add { } remove { } }

        public void Raise(PlaybackStatus status) => _statusChanged?.Invoke(this, status);

        public Task PlayAsync(PlaybackRequest request, CancellationToken ct = default) =>
            OnPlay?.Invoke(request, ct) ?? Task.CompletedTask;

        public Task PauseAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task ResumeAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task StopAsync(CancellationToken ct = default)
        {
            StopCalls++;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
