namespace Foam.AspNetCore.Tests;

internal static partial class TextResponses
{
    [Step]
    internal readonly partial record struct Echo(string? Text)
    {
        private string? Execute() => Text;
    }
}
