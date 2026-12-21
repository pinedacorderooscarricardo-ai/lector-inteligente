namespace Lector.TestSupport;

/// <summary>
/// Plazos compartidos por las suites. No son la sincronización de la prueba:
/// solo convierten un interbloqueo o una regresión en un fallo con diagnóstico
/// en lugar de dejar la suite colgada.
/// </summary>
public static class TestTimeouts
{
    /// <summary>Pruebas unitarias con dobles deterministas.</summary>
    public static TimeSpan Unit { get; } = TimeSpan.FromSeconds(10);

    /// <summary>Integración de clase A (motor real, salida en memoria).</summary>
    public static TimeSpan Integration { get; } = TimeSpan.FromSeconds(30);

    /// <summary>Integración con hardware/TTS reales (clases B y D).</summary>
    public static TimeSpan Hardware { get; } = TimeSpan.FromMinutes(3);
}
