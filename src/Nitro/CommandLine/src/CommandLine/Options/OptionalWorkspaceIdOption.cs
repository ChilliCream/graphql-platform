namespace ChilliCream.Nitro.CommandLine;

internal sealed class OptionalWorkspaceIdOption : Option<string>
{
    public const string OptionName = "--workspace-id";

    public OptionalWorkspaceIdOption() : base(OptionName)
    {
        Description = "The ID of the workspace";
        Required = false;
        this.DefaultFromEnvironmentValue(EnvironmentVariables.WorkspaceId);
    }
}
