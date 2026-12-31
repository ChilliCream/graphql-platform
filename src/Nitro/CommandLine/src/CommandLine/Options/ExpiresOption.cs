namespace ChilliCream.Nitro.CommandLine;

internal sealed class ExpiresOption : Option<int>
{
    public ExpiresOption() : base("--expires")
    {
        Description = "The expiration time of the personal access token in days";
        Required = false;
        this.DefaultFromEnvironmentValue(EnvironmentVariables.Expires, defaultValue: 180);
    }
}
