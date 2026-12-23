namespace ChilliCream.Nitro.CommandLine.Commands.PersonalAccessTokens;

internal sealed class PersonalAccessTokenCommand : Command
{
    public PersonalAccessTokenCommand() : base("pat")
    {
        Description = "Manage personal access tokens.";

        Subcommands.Add(new CreatePersonalAccessTokenCommand());
        Subcommands.Add(new RevokePersonalAccessTokenCommand());
        Subcommands.Add(new ListPersonalAccessTokenCommand());
    }
}
