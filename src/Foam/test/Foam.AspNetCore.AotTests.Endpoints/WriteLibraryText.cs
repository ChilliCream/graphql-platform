namespace Foam.AspNetCore.AotTests.Endpoints;

[Step]
internal sealed partial record WriteLibraryText(string Value)
{
    private string Execute() => Value;
}
