using ChilliCream.Nitro.CommandLine.Commands.Telemetry.Attributes;
using ChilliCream.Nitro.CommandLine.Commands.Telemetry.Services;

namespace ChilliCream.Nitro.CommandLine.Commands.Telemetry;

internal sealed class TelemetryCommand : Command
{
    public TelemetryCommand() : base("telemetry")
    {
        Description = "Inspect workspace telemetry.";

        Subcommands.Add(new AttributesCommand());
        Subcommands.Add(new Logs.LogsCommand());
        Subcommands.Add(new ServicesCommand());
        Subcommands.Add(new Traces.TracesCommand());
    }
}
