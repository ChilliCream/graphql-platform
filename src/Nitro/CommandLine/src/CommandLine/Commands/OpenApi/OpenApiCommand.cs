namespace ChilliCream.Nitro.CommandLine.Commands.OpenApi;

internal sealed class OpenApiCommand : Command
{
    public OpenApiCommand() : base("openapi")
    {
        Description = "Manage OpenAPI collections.";

        Subcommands.Add(new CreateOpenApiCollectionCommand());
        Subcommands.Add(new DeleteOpenApiCollectionCommand());
        Subcommands.Add(new ListOpenApiCollectionCommand());
        Subcommands.Add(new UploadOpenApiCollectionCommand());
        Subcommands.Add(new PublishOpenApiCollectionCommand());
        Subcommands.Add(new ValidateOpenApiCollectionCommand());
    }
}
