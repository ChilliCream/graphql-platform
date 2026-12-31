using System.Text.RegularExpressions;

namespace Foam.Analyzers.Tests;

internal static partial class LegacyFactoryFixture
{
    // Recover the top-level step records for rows that still exercise generated Steps.
    public static string Ungroup(string source)
        => Group()
            .Replace(
                source,
                static match =>
                    string.Join(
                        '\n',
                        match.Groups[2].Value.Split('\n').Select(static line => line.Length == 0 ? line : line[4..])));

    [GeneratedRegex(@"(?m)^([ ]*)public static partial class S\n\1\{\n([\s\S]*?)^\1\}\n?")]
    private static partial Regex Group();
}
