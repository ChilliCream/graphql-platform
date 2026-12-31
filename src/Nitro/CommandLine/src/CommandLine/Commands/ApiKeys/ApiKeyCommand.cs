namespace ChilliCream.Nitro.CommandLine.Commands.ApiKeys;

internal sealed class ApiKeyCommand : Command
{
    public ApiKeyCommand() : base("api-key")
    {
        Description = "Manage API keys.";

        Subcommands.Add(new CreateApiKeyCommand());
        Subcommands.Add(new DeleteApiKeyCommand());
        Subcommands.Add(new ListApiKeyCommand());
    }
}
