using System.Globalization;
using Lector.Cli.Configuration;

namespace Lector.Cli.Commands;

/// <summary>Ajusta la velocidad de lectura del comando en curso y siguientes.</summary>
public sealed class RateCommand : CliCommand
{
    public RateCommand()
        : base("velocidad", "velocidad <n>",
            $"Velocidad de {CliOptionValidator.RateRange} (1.0 = normal)", "rate")
    {
    }

    public override Task<CliCommandOutcome> ExecuteAsync(CliCommandContext context,
        IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(arguments);

        if (arguments.Count == 0)
        {
            context.Errors.ShowUsage($"velocidad <{CliOptionValidator.RateRange}>");
            return Task.FromResult(CliCommandOutcome.Failure);
        }

        if (CliOptionValidator.TryParseRate(arguments[0], out var rate))
        {
            context.State.Rate = rate;
            context.Console.WriteLine(
                $"Velocidad: {rate.ToString("0.00", CultureInfo.InvariantCulture)}x");
        }
        else
        {
            // Igual que antes: un valor inválido se informa pero no es un error
            // de uso del comando (el código de salida sigue siendo 0).
            context.Errors.ShowRateOutOfRange();
        }
        return Task.FromResult(CliCommandOutcome.Success);
    }
}
