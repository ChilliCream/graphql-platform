using System.Runtime.CompilerServices;

namespace Foam.Analyzers.Tests;

internal static class SnapshotStrictMode
{
    [ModuleInitializer]
    internal static void EnableByDefault()
    {
        const string variable = "COOKIE_CRUMBLE_STRICT_MODE";

        // CookieCrumble enables strict mode only for 'true' or 'on'.
        // To create a new snapshot deliberately, run its test once with COOKIE_CRUMBLE_STRICT_MODE=false.
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(variable)))
        {
            Environment.SetEnvironmentVariable(variable, "true");
        }
    }
}
