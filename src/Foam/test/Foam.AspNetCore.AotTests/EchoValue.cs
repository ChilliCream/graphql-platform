namespace Foam.AspNetCore.AotTests;

internal static partial class Responses
{
    [Step]
    internal sealed partial record EchoValue<T>(T Value)
    {
        private T Execute() => Value;
    }
}
