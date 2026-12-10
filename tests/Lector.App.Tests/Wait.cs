namespace Lector.App.Tests;

internal static class Wait
{
    /// <summary>
    /// Espera acotada para continuaciones fire-and-forget que cruzan hilos.
    /// No es una espera arbitraria: la condición se comprueba y el tiempo máximo
    /// convierte un bloqueo en un fallo con diagnóstico.
    /// </summary>
    public static async Task UntilAsync(Func<bool> condition, string? message = null)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException(message ?? "La condición no se cumplió a tiempo.");
            await Task.Delay(10);
        }
    }
}
