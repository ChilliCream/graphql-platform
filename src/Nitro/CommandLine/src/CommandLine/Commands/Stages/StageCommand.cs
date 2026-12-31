namespace ChilliCream.Nitro.CommandLine.Commands.Stages;

internal sealed class StageCommand : Command
{
    public StageCommand() : base("stage")
    {
        Description = "Manage stages.";

        Subcommands.Add(new EditStagesCommand());
        Subcommands.Add(new DeleteStageCommand());
        Subcommands.Add(new ListStagesCommand());
    }
}
