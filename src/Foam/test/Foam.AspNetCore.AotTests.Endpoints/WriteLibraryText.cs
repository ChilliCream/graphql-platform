namespace Foam.AspNetCore.AotTests.Endpoints;

internal static partial class Responses
{
    [Step]
    internal sealed partial record WriteLibraryText(string Value)
    {
        private string Execute() => Value;
    }
}
