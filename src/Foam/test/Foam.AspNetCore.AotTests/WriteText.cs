namespace Foam.AspNetCore.AotTests;

internal static partial class Responses
{
    [Step]
    internal sealed partial record WriteText(string Value)
    {
        private string Execute() => Value;
    }
}
