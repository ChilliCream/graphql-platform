using System.Text.RegularExpressions;

namespace Foam.Tests;

public sealed class RuntimeDiagnosticCatalogTests
{
    [Fact]
    public void Catalog_Should_ListEveryRuntimeCode()
    {
        // arrange
        var foamRoot = FindFoamRoot();
        var source = File.ReadAllText(Path.Combine(foamRoot, "src", "Foam", "ThrowHelper.cs"));
        var catalog = File.ReadAllText(Path.Combine(foamRoot, "docs", "diagnostics", "README.md"));

        // act
        var sourceCodes = Regex
            .Matches(source, "\"(FOAM9[0-9]{2})\"")
            .Select(static match => match.Groups[1].Value)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();
        var catalogCodes = Regex
            .Matches(catalog, @"(?m)^\| (?:\[)?(FOAM9[0-9]{2})(?:\]\([^\r\n)]+\))? \|")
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
}
