namespace Foam.AspNetCore.Tests;

[Step]
internal readonly partial record struct Echo(string? Text)
{
    private string? Execute() => Text;
}
