using Lector.Cli.Configuration;

namespace Lector.Cli.Commands;

/// <summary>Ajusta el volumen de lectura (0 a 100).</summary>
public sealed class VolumeCommand : CliCommand
{
    public VolumeCommand()
        : base("volumen", "volumen <n>", $"Volumen de {CliOptionValidator.VolumeRange}", "volume")
    {
    }

    public override Task<CliCommandOutcome> ExecuteAsync(CliCommandContext context,
        IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(arguments);

        if (arguments.Count == 0)
        {
            context.Errors.ShowUsage($"volumen <{CliOptionValidator.VolumeRange}>");
            return Task.FromResult(CliCommandOutcome.Failure);
        }

        if (CliOptionValidator.TryParseVolume(arguments[0], out var volume))
        {
            context.State.Volume = volume / 100.0;
            context.Console.WriteLine($"Volumen: {volume}%");
        }
        else
        {
            context.Errors.ShowVolumeOutOfRange();
        }
        return Task.FromResult(CliCommandOutcome.Success);
    }
}
