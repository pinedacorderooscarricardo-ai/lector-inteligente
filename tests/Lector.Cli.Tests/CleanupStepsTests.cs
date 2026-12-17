using System.Runtime.Versioning;
using Lector.Cli;
using Xunit;

namespace Lector.Cli.Tests;

/// <summary>
/// La limpieza del proceso no puede detenerse en el primer fallo ni propagar un
/// error secundario que oculte el original: todos los pasos se ejecutan y cada
/// fallo se reporta.
/// </summary>
[SupportedOSPlatform("windows")]
public class CleanupStepsTests
{
    [Fact]
    public async Task RunCleanupSteps_ContinuesAfterFailuresAndReportsEachError()
    {
        var executed = new List<string>();
        var reported = new List<(string Message, Exception Error)>();
        var stopError = new InvalidOperationException("fallo al detener");
        var servicesError = new IOException("fallo al liberar servicios");

        await Program.RunCleanupStepsAsync(new (string Message, Func<Task> Step)[]
        {
            ("detener", () => { executed.Add("detener"); return Task.FromException(stopError); }),
            ("reproductor", () => { executed.Add("reproductor"); return Task.CompletedTask; }),
            ("servicios", () => { executed.Add("servicios"); return Task.FromException(servicesError); }),
            ("pools", () => { executed.Add("pools"); return Task.CompletedTask; })
        }, (message, error) => reported.Add((message, error)));

        Assert.Equal(new[] { "detener", "reproductor", "servicios", "pools" }, executed);
        Assert.Equal(2, reported.Count);
        Assert.Equal("detener", reported[0].Message);
        Assert.Same(stopError, reported[0].Error);
        Assert.Equal("servicios", reported[1].Message);
        Assert.Same(servicesError, reported[1].Error);
    }

    [Fact]
    public async Task RunCleanupSteps_WithoutFailures_DoesNotReport()
    {
        var executed = 0;
        var reported = 0;

        await Program.RunCleanupStepsAsync(new (string Message, Func<Task> Step)[]
        {
            ("uno", () => { executed++; return Task.CompletedTask; }),
            ("dos", () => { executed++; return Task.CompletedTask; })
        }, (_, _) => reported++);

        Assert.Equal(2, executed);
        Assert.Equal(0, reported);
    }
}
