namespace Lector.Cli;

/// <summary>
/// Códigos de salida documentados de la consola. Ctrl+C no produce 130: la
/// consola captura la señal, detiene la lectura y termina por su flujo normal.
/// </summary>
public static class CliExitCodes
{
    /// <summary>Comando completado (también ayuda, salida normal y modo interactivo).</summary>
    public const int Success = 0;

    /// <summary>Error de uso (comando desconocido o argumento faltante) o excepción no controlada.</summary>
    public const int Failure = 1;
}
