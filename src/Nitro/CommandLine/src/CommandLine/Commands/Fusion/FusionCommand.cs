using ChilliCream.Nitro.CommandLine.Commands.Fusion.Publish;
using ChilliCream.Nitro.CommandLine.Commands.Fusion.Settings;
using ChilliCream.Nitro.CommandLine.Commands.Fusion.SourceSchema;

namespace ChilliCream.Nitro.CommandLine.Commands.Fusion;

internal sealed class FusionCommand : Command
{
    public FusionCommand() : base("fusion")
    {
        Description = "Manage Fusion configurations.";

        Subcommands.Add(new FusionComposeCommand());
        Subcommands.Add(new FusionDownloadCommand());
        Subcommands.Add(new FusionMigrateCommand());
        Subcommands.Add(new FusionPublishCommand());
        Subcommands.Add(new FusionSettingsCommand());
        Subcommands.Add(new FusionSourceSchemaCommand());
        Subcommands.Add(new FusionValidateCommand());
        Subcommands.Add(new FusionUploadCommand());
    }
}
