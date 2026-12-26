using System.Runtime.Versioning;
using System.Text;
using Lector.Infrastructure.Diagnostics;
using Lector.Shared.Errors;

namespace Lector.Cli;

/// <summary>
/// Punto de entrada de la consola. Solo comprueba la plataforma, prepara la
/// consola, ejecuta <see cref="CliRuntime"/> y garantiza el cierre ordenado:
/// la lógica de comandos vive en CliApplication y sus módulos.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        // La síntesis usa SAPI 5 (System.Speech), disponible solo en Windows. El TFM
        // sigue siendo net10.0 para que el proyecto compile y sus pruebas corran en
        // cualquier SO; el guard evita un fallo opaco al ejecutar en otra plataforma.
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine(
                "Lector Inteligente (CLI) usa la voz SAPI de Windows y solo puede ejecutarse en Windows.");
            return CliExitCodes.Failure;
        }

        await using var runtime = new CliRuntime();
        try
        {
            ConfigureConsole();
            return await runtime.RunAsync(args).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(
                $"Error: {LocalFileDiagnosticsSink.Redact(UserFacingErrors.Describe(ex), 1000)}");
            return CliExitCodes.Failure;
        }
    }

    private static void ConfigureConsole()
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.InputEncoding = Encoding.UTF8;
        }
        catch (IOException) { /* consola redirigida: se conserva la codificación del sistema */ }
    }

    /// <summary>
    /// Ejecuta todos los pasos de limpieza aunque alguno falle y reporta cada
    /// error sin propagarlo: un fallo de cierre no puede ocultar la causa
    /// original ni impedir liberar los recursos restantes. Es interno para que
    /// las pruebas puedan verificar la secuencia sin depender del proceso real.
    /// </summary>
    internal static async Task RunCleanupStepsAsync(
        IEnumerable<(string Message, Func<Task> Step)> steps,
        Action<string, Exception> report)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(report);

        foreach (var (message, step) in steps)
        {
            try { await step().ConfigureAwait(false); }
            catch (Exception ex) { report(message, ex); }
        }
    }
}
