using System.Reflection;
using System.Text.RegularExpressions;
using HotChocolate.Fusion.Logging;

namespace HotChocolate.Fusion.Docs;

public sealed partial class LogEntryDocumentationTests
{
    [Fact]
    public void ConceptUrl_Should_BeMappedForEveryLogEntryCode()
    {
        // arrange
        var codes = GetLogEntryCodes();

        // act
        var unmapped = codes
            .Where(code =>
            {
                var entry = new LogEntry { Code = code };
                return entry.ConceptUrl is null || entry.DocumentationUrl is null;
            })
            .ToArray();

        // assert
        Assert.Empty(unmapped);
        Assert.Equal(codes.Length, LogEntryDocumentation.ConceptPaths.Count);
    }

    [Fact]
    public void DocumentationUrl_Should_UseTheKebabCaseCode()
    {
        // arrange
        var entry = new LogEntry { Code = LogEntryCodes.InvalidFieldSharing };

        // act
        var url = entry.DocumentationUrl;

        // assert
        Assert.Equal(
            "https://chillicream.com/docs/fusion/composition-errors/invalid-field-sharing",
            url);
    }

    [Fact]
    public void ConceptUrl_Should_PointToAnExistingHeading_ForEveryLogEntryCode()
    {
        // arrange
        var paths = LogEntryDocumentation.ConceptPaths.Values.Distinct().ToArray();

        // act
        var unresolved = paths.Where(path => !Resolves(path)).ToArray();

        // assert
        Assert.Empty(unresolved);
    }

    [Fact]
    public void DocumentationUrl_Should_BeNull_When_CodeIsNotACompositionCode()
    {
        // arrange
        var entry = new LogEntry { Code = "HCV0026" };

        // act
        var urls = (entry.DocumentationUrl, entry.ConceptUrl);

        // assert
        Assert.Equal((null, null), urls);
    }

    private static string[] GetLogEntryCodes()
        => typeof(LogEntryCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToArray();

    private static bool Resolves(string path)
    {
        var parts = path.Split('#');
        var file = System.IO.Path.Combine(FusionDocs.Root, parts[0] + ".md");

        if (!File.Exists(file))
        {
            return false;
        }

        return parts.Length == 1
            || File.ReadLines(file)
                .Select(line => HeadingPattern().Match(line))
                .Any(match => match.Success && FusionDocs.Slugify(match.Groups[1].Value) == parts[1]);
    }

    [GeneratedRegex(@"^#{1,6}\s+(.+)$")]
    private static partial Regex HeadingPattern();
}
