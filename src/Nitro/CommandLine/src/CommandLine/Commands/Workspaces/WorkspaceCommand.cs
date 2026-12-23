namespace ChilliCream.Nitro.CommandLine.Commands.Workspaces;

internal sealed class WorkspaceCommand : Command
{
    public WorkspaceCommand() : base("workspace")
    {
        Description = "Manage workspaces.";

        Subcommands.Add(new CreateWorkspaceCommand());
        Subcommands.Add(new CurrentWorkspaceCommand());
        Subcommands.Add(new SetDefaultWorkspaceCommand());
        Subcommands.Add(new ListWorkspaceCommand());
        Subcommands.Add(new ShowWorkspaceCommand());
    }
}
