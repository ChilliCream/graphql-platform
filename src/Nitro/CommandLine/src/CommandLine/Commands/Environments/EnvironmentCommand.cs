namespace ChilliCream.Nitro.CommandLine.Commands.Environments;

internal sealed class EnvironmentCommand : Command
{
    public EnvironmentCommand() : base("environment")
    {
        Description = "Manage environments.";

        Subcommands.Add(new CreateEnvironmentCommand());
        Subcommands.Add(new ListEnvironmentCommand());
        Subcommands.Add(new ShowEnvironmentCommand());
    }
}
