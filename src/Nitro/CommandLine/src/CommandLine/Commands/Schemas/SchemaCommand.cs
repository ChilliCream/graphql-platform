namespace ChilliCream.Nitro.CommandLine.Commands.Schemas;

internal sealed class SchemaCommand : Command
{
    public SchemaCommand() : base("schema")
    {
        Description = "Manage schemas.";

        Subcommands.Add(new PublishSchemaCommand());
        Subcommands.Add(new ValidateSchemaCommand());
        Subcommands.Add(new UploadSchemaCommand());
        Subcommands.Add(new DownloadSchemaCommand());
    }
}
