namespace ChilliCream.Nitro.CommandLine.Commands.Fusion.Settings;

internal sealed class FusionSettingsCommand : Command
{
    public FusionSettingsCommand() : base("settings")
    {
        Description = "Manage Fusion settings.";

        Subcommands.Add(new FusionSettingsSetCommand());
    }
}
