namespace Foam.AspNetCore.AotTests;

[Step]
internal sealed partial record EchoValue<T>(T Value)
{
    private T Execute() => Value;
}
