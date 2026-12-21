namespace ChilliCream.Nitro.CommandLine;

internal sealed class OptionalRouterContextFileOption : Option<string>
{
    public OptionalRouterContextFileOption() : base("--router-context-file")
    {
        Description = "The path to the gateway's router context SDL file";
        this.LegalFilePathsOnly();
    }
}
