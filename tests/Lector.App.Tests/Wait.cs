namespace Lector.App.Tests;

internal static class Wait
{
    /// <summary>
    /// Espera acotada para continuaciones fire-and-forget que cruzan hilos.
    /// No es una espera arbitraria: la condición se comprueba y el tiempo máximo
    /// convierte un bloqueo en un fallo con diagnóstico.
    /// </summary>
    public static Task UntilAsync(Func<bool> condition, string? message = null)
    {
        if (message is null)
            return UntilAsync(condition, messageFactory: null);
        return UntilAsync(condition, () => message);
    }

    /// <summary>
    /// Variante con diagnóstico perezoso: el mensaje se construye al agotarse el
    /// plazo, no antes de esperar, para reflejar el estado real del fallo.
    /// </summary>
    public static async Task UntilAsync(Func<bool> condition, Func<string>? messageFactory)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException(messageFactory?.Invoke() ?? "La condición no se cumplió a tiempo.");
            await Task.Delay(10);
        }
    }
}
