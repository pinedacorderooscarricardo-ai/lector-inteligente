using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// FASE 7 (observabilidad): el motor registra el ciclo de vida de cada sesión con
/// su generación como identificador de correlación, y nunca el texto del usuario.
/// El registro en memoria sustituye al sink real; nada aquí mide audio.
/// </summary>
public class PlaybackDiagnosticsTests
{
    // Marcador reconocible: ninguna entrada de diagnóstico debe contenerlo.
    private const string SecretText = "ZORRO_SECRETO|OTRO_SECRETO";
    private static readonly TimeSpan Timeout = SkipTestKit.Timeout;

    private static Task HoldUntilCanceled(CancellationToken ct) =>
        Task.Delay(System.Threading.Timeout.Infinite, ct);

    private sealed class RecordingSink : IDiagnosticsSink
    {
        private readonly object _sync = new();
        private readonly List<(DiagnosticLevel Level, string Category, string Message)> _entries = new();

        public (DiagnosticLevel Level, string Category, string Message)[] Snapshot()
        {
            lock (_sync) return _entries.ToArray();
        }

        public void Log(DiagnosticLevel level, string category, string message,
            Exception? exception = null)
        {
            lock (_sync) _entries.Add((level, category, message));
        }
    }

    [Fact]
    public async Task Buffered_PlayToCompletion_LogsLifecycleWithGenerationAndWithoutUserText()
    {
        var sink = new RecordingSink();
        var engine = new ScriptedSpeechEngine();
        await using var playback = new SpeechPlaybackEngine(
            engine, new GatedAudioOutput(), new LegacyPipeSegmenter(), diagnostics: sink);
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest(SecretText));
        var completed = await recorder.WaitForStateAsync(PlaybackState.Completed);

        var entries = sink.Snapshot();
        var messages = entries.Select(e => e.Message).ToArray();
        Assert.Contains(messages, m => m.Contains("Sesión iniciada"));
        Assert.Contains(messages, m => m.Contains("Lectura completada"));
        // Correlación por sesión en todas las entradas y ninguna fuga de texto.
        Assert.All(messages, m => Assert.Contains($"[sesión {completed.SessionGeneration}]", m));
        Assert.All(messages, m => Assert.DoesNotContain("SECRETO", m));
        Assert.All(entries, e => Assert.Equal(nameof(SpeechPlaybackEngine), e.Category));
    }

    [Fact]
    public async Task Buffered_Stop_LogsStopWithoutDuplicatingTheTerminalState()
    {
        var sink = new RecordingSink();
        var output = new GatedAudioOutput
        {
            PlayGate = (_, _, ct) => HoldUntilCanceled(ct)
        };
        await using var playback = new SpeechPlaybackEngine(
            new ScriptedSpeechEngine(), output, new LegacyPipeSegmenter(), diagnostics: sink);
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest(SecretText));
        await output.WaitForPlayStartedAsync(1).WaitAsync(Timeout);
        var playing = await recorder.WaitAsync(s => s.State == PlaybackState.Playing);
        await playback.StopAsync().WaitAsync(Timeout);

        var messages = sink.Snapshot().Select(e => e.Message).ToArray();
        Assert.Contains(messages, m => m.Contains("Sesión detenida"));
        Assert.All(messages, m => Assert.Contains($"[sesión {playing.SessionGeneration}]", m));
        Assert.All(messages, m => Assert.DoesNotContain("SECRETO", m));
    }

    [Fact]
    public async Task Direct_PauseResumeAndCompletion_LogLifecycle()
    {
        var sink = new RecordingSink();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new ScriptedDirectEngine
        {
            Gate = (_, _, _) => release.Task
        };
        await using var playback = new DirectSpeechPlaybackEngine(
            engine, new LegacyPipeSegmenter(), diagnostics: sink);
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest(SecretText));
        await engine.WaitForSpeakStartAsync("ZORRO_SECRETO").WaitAsync(Timeout);
        await playback.PauseAsync();
        release.TrySetResult();
        await playback.ResumeAsync();
        await recorder.WaitForStateAsync(PlaybackState.Completed);

        var entries = sink.Snapshot();
        var messages = entries.Select(e => e.Message).ToArray();
        Assert.Contains(messages, m => m.Contains("Sesión iniciada"));
        Assert.Contains(messages, m => m.Contains("Reproducción pausada"));
        Assert.Contains(messages, m => m.Contains("Reproducción reanudada"));
        Assert.Contains(messages, m => m.Contains("Lectura completada"));
        Assert.All(messages, m => Assert.DoesNotContain("SECRETO", m));
        Assert.All(entries, e => Assert.Equal(nameof(DirectSpeechPlaybackEngine), e.Category));
    }

    [Fact]
    public async Task Buffered_SynthesisFailures_AreLoggedAsWarningsOrErrorsWithoutUserText()
    {
        var sink = new RecordingSink();
        var engine = new ScriptedSpeechEngine
        {
            Gate = (_, _, _) => throw new InvalidOperationException("fallo simulado")
        };
        await using var playback = new SpeechPlaybackEngine(
            engine, new GatedAudioOutput(), new LegacyPipeSegmenter(), diagnostics: sink);
        using var recorder = new StatusRecorder(playback);

        await playback.PlayAsync(new PlaybackRequest(SecretText));
        await recorder.WaitForStateAsync(PlaybackState.Error);

        var entries = sink.Snapshot();
        Assert.Contains(entries, e => e.Level is DiagnosticLevel.Warning or DiagnosticLevel.Error);
        Assert.All(entries, e => Assert.DoesNotContain("SECRETO", e.Message));
    }
}
