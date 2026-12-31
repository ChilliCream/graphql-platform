namespace ChilliCream.Nitro.CommandLine.Commands.Mcp;

internal sealed class McpCommand : Command
{
    public McpCommand() : base("mcp")
    {
        Description = "Manage MCP feature collections.";

        Subcommands.Add(new CreateMcpFeatureCollectionCommand());
        Subcommands.Add(new DeleteMcpFeatureCollectionCommand());
        Subcommands.Add(new ListMcpFeatureCollectionCommand());
        Subcommands.Add(new UploadMcpFeatureCollectionCommand());
        Subcommands.Add(new PublishMcpFeatureCollectionCommand());
        Subcommands.Add(new ValidateMcpFeatureCollectionCommand());
    }
}
