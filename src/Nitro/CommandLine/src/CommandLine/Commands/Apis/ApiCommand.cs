namespace ChilliCream.Nitro.CommandLine.Commands.Apis;

internal sealed class ApiCommand : Command
{
    public ApiCommand() : base("api")
    {
        Description = "Manage APIs.";

        Subcommands.Add(new CreateApiCommand());
        Subcommands.Add(new DeleteApiCommand());
        Subcommands.Add(new ListApiCommand());
        Subcommands.Add(new ShowApiCommand());
        Subcommands.Add(new SetApiSettingsApiCommand());
    }
}
