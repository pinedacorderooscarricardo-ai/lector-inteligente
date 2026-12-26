using Lector.Cli.Services;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Cli.Tests;

/// <summary>
/// El servicio de reproducción encapsula el estado del motor y la coordinación
/// en segundo plano: los comandos solo lo invocan.
/// </summary>
public class CliPlaybackServiceTests
{
    [Fact]
    public async Task Pause_WithoutPlayback_OnlyReports()
    {
        var (service, playback, console) = Create();

        await service.PauseAsync();

        Assert.Equal(0, playback.PauseCalls);
        Assert.Contains("No hay una lectura en curso.", console.OutputText,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task PauseAndResume_WithActivePlayback_Delegate()
    {
        var (service, playback, console) = Create();
        playback.State = PlaybackState.Playing;

        await service.PauseAsync();
        Assert.Equal(1, playback.PauseCalls);

        playback.State = PlaybackState.Paused;
        await service.ResumeAsync();
        Assert.Equal(1, playback.ResumeCalls);
        Assert.Contains("Lectura reanudada.", console.OutputText, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateRequest_SnapshotsStatePreferences()
    {
        var (service, _, _) = Create();
        var state = new CliState { VoiceId = "v1", Rate = 1.2, Volume = 0.5 };

        var request = service.CreateRequest(state, "hola");

        Assert.Equal("hola", request.SpokenText);
        Assert.Equal("v1", request.VoiceId);
        Assert.Equal(1.2, request.Rate, 3);
        Assert.Equal(0.5, request.Volume, 3);
        Assert.Equal(900, request.MaxFragmentLength);
        Assert.Equal(2, request.PrefetchFragments);
    }

    [Fact]
    public async Task PlayAsync_WithCancelledToken_ReportsCancellation()
    {
        var (service, playback, console) = Create();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await service.PlayAsync(service.CreateRequest(new CliState(), "hola"), cts.Token);

        Assert.Equal(PlaybackCompletionReason.Cancelled, result.Reason);
        Assert.Contains("[lectura cancelada]", console.OutputText, StringComparison.Ordinal);
        Assert.Equal(0, playback.StopCalls);
    }

    [Fact]
    public async Task TryStartBackground_RejectsASecondReadingAndStopsTheFirst()
    {
        var (service, playback, console) = Create();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        playback.OnPlay = async (request, _) =>
        {
            await release.Task;
            playback.Raise(new PlaybackStatus(PlaybackState.Playing, 1, 1, 0, request.SpokenText));
            playback.Raise(new PlaybackStatus(PlaybackState.Completed, 1, 1, 1, request.SpokenText));
        };

        var request = service.CreateRequest(new CliState(), "hola");
        Assert.True(service.TryStartBackground(request));
        Assert.False(service.TryStartBackground(request));

        var stopping = service.StopAsync();
        release.TrySetResult();
        await stopping.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, playback.StopCalls);
        Assert.Contains("Lectura detenida.", console.OutputText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BackgroundFailure_IsReportedWithoutKillingTheLoop()
    {
        var (service, playback, console) = Create();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        playback.OnPlay = async (_, _) =>
        {
            started.TrySetResult();
            await release.Task;
            throw new InvalidOperationException("fallo de audio");
        };

        Assert.True(service.TryStartBackground(service.CreateRequest(new CliState(), "hola")));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var stopping = service.StopAsync();
        release.TrySetResult();
        await stopping.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains("Error de reproducción", console.ErrorText, StringComparison.Ordinal);
    }

    private static (CliPlaybackService Service, FakePlayback Playback, FakeConsole Console) Create()
    {
        var console = new FakeConsole();
        var playback = new FakePlayback();
        var session = new PlaybackSession(playback, console.Out, TimeSpan.FromSeconds(5));
        var service = new CliPlaybackService(playback, session, new CliPlaybackCoordinator(), console);
        return (service, playback, console);
    }
}
