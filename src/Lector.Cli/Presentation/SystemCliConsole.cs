namespace Lector.Cli.Presentation;

/// <summary>Implementación de <see cref="ICliConsole"/> sobre la consola del proceso.</summary>
public sealed class SystemCliConsole : ICliConsole
{
    public TextWriter Out => Console.Out;

    public TextWriter Error => Console.Error;

    public void Write(string text) => Console.Write(text);

    public void WriteLine(string? text = null) => Console.WriteLine(text);

    public string? ReadLine() => Console.ReadLine();
}
