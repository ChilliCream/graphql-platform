namespace Foam.AspNetCore.AotTests;

[Step]
internal sealed partial record WriteText(string Value)
{
    private string Execute() => Value;
}
