using System.Text.RegularExpressions;

namespace Foam.Tests;

public sealed partial class RuntimeDiagnosticCatalogTests
{
    [Fact]
    public void Catalog_Should_ListEveryRuntimeCode()
    {
        // arrange
        var foamRoot = FindFoamRoot();
        var sources = new[] { "Foam", "Foam.AspNetCore" }.Select(project =>
            File.ReadAllText(Path.Combine(foamRoot, "src", project, "ThrowHelper.cs"))
        );
        var catalog = File.ReadAllText(
            Path.Combine(foamRoot, "..", "..", "website", "content", "docs", "foam", "diagnostics", "index.md"));

        // act
        var sourceCodes = sources
            .SelectMany(static source => SourceCode().Matches(source))
            .Select(static match => match.Groups[1].Value)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();
        var catalogCodes = CatalogRow()
            .Matches(catalog)
            .Select(static match => match.Groups[1].Value)
            .Order(StringComparer.Ordinal)
            .ToArray();

        // assert
        Assert.NotEmpty(sourceCodes);
        Assert.Equal(sourceCodes, catalogCodes);
    }

    private static string FindFoamRoot()
    {
        for (
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            directory is not null;
            directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Foam.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("Could not find the Foam solution directory.");
    }

    [GeneratedRegex("\"(FOAM9[0-9]{2})\"")]
    private static partial Regex SourceCode();

    [GeneratedRegex(@"^\| \[(FOAM9[0-9]{2})\]\([^\r\n)]+\) \|", RegexOptions.Multiline)]
    private static partial Regex CatalogRow();
}
