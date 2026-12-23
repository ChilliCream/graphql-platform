using System.Text.RegularExpressions;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Options;

namespace HotChocolate.Fusion.Docs;

public sealed partial class CompositionErrorPageTests
{
    private const string SpecificationUrl = "https://graphql.github.io/graphql-federation-spec/draft/#sec-";

    private static readonly HashSet<string> s_codesWithoutSchemaExample =
    [
        LogEntryCodes.ConflictingApolloFederationVersion,
        LogEntryCodes.ConflictingSourceSchemaName,
        LogEntryCodes.FederationV1DirectiveNotSupported,
        LogEntryCodes.InvalidApolloFederationSupportSettings,
        LogEntryCodes.InvalidCostPlanCacheSizeSetting,
        LogEntryCodes.InvalidDefaultListSizeSetting,
        LogEntryCodes.InvalidEnumValuesMergeBehavior,
        LogEntryCodes.InvalidMaxFieldCostSetting,
        LogEntryCodes.InvalidMaxResponseSizeSetting,
        LogEntryCodes.InvalidMaxTypeCostSetting,
        LogEntryCodes.InvalidNodeResolution,
        LogEntryCodes.InvalidShareableFieldRuntimeTypeRouting,
        LogEntryCodes.SourceSchemaDevUrlMissing,
        LogEntryCodes.SourceSchemaUrlVariableUnresolved
    ];

    // The other codes that the example of a page reports because the rules always fire together.
    private static readonly Dictionary<string, string[]> s_accompanyingCodes = new()
    {
        [LogEntryCodes.ExternalUnused] = [LogEntryCodes.ProvidesFieldsMissingExternal],
        [LogEntryCodes.InterfaceObjectNoInterface] = [LogEntryCodes.InterfaceObjectKeyMismatch],
        [LogEntryCodes.ReferenceToInternalType] = [LogEntryCodes.EmptyMergedObjectType]
    };

    public static TheoryData<string> Pages
        => [.. GetPageFileNames()];

    public static TheoryData<string> PagesWithSchemaExample
        => [.. GetPageFileNames().Where(file => !s_codesWithoutSchemaExample.Contains(CompositionErrorPage.GetCode(file)))];

    [Theory]
    [MemberData(nameof(Pages))]
    public void Page_Should_FollowTheTemplate(string fileName)
    {
        // act
        var page = CompositionErrorPage.Load(fileName);

        // assert
        Assert.Equal(page.Code, page.Title);
        Assert.False(string.IsNullOrWhiteSpace(page.Description));
        Assert.Equal(
            ["Example", "Fix", "See also"],
            page.Sections.Where(section => section is "Example" or "Fix" or "See also"));
        Assert.Equal(["Example", "Fix"], page.Sections.Take(2));
        Assert.Equal("See also", page.Sections[^1]);
    }

    [Theory]
    [MemberData(nameof(PagesWithSchemaExample))]
    public void Example_Should_ReportTheDocumentedMessages(string fileName)
    {
        // arrange
        var page = CompositionErrorPage.Load(fileName);
        var log = new CompositionLog();

        // act
        new SchemaComposer(page.ExampleSchemas, new SchemaComposerOptions(), log).Compose();

        // assert
        Assert.Equal(
            page.ExpectedMessages,
            string.Join('\n', log.Where(entry => entry.Code == page.Code).Select(entry => entry.Message)));
    }

    [Theory]
    [MemberData(nameof(PagesWithSchemaExample))]
    public void Example_Should_ReportOnlyTheDocumentedCode(string fileName)
    {
        // arrange
        var page = CompositionErrorPage.Load(fileName);
        var log = new CompositionLog();
        var expected = s_accompanyingCodes.TryGetValue(page.Code, out var codes) ? codes : [];

        // act
        new SchemaComposer(page.ExampleSchemas, new SchemaComposerOptions(), log).Compose();

        // assert
        Assert.Equal(
            expected.Order(StringComparer.Ordinal),
            log.Select(entry => entry.Code)
                .Where(code => code != page.Code)
                .Distinct()
                .Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(PagesWithSchemaExample))]
    public void Fix_Should_ComposeWithoutDiagnostics(string fileName)
    {
        // arrange
        var page = CompositionErrorPage.Load(fileName);
        var fixedNames = page.FixSchemas.Select(schema => schema.Name).ToHashSet();
        var sourceSchemas = page.ExampleSchemas
            .Where(schema => !fixedNames.Contains(schema.Name))
            .Concat(page.FixSchemas)
            .ToArray();
        var log = new CompositionLog();

        // act
        var result = new SchemaComposer(sourceSchemas, new SchemaComposerOptions(), log).Compose();

        // assert
        Assert.NotEmpty(page.FixSchemas);
        Assert.Empty(log.Select(entry => $"{entry.Code}: {entry.Message}"));
        Assert.True(result.IsSuccess);
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void SeeAlso_Should_LinkTheConceptOfTheCode(string fileName)
    {
        // arrange
        var page = CompositionErrorPage.Load(fileName);

        // act
        var conceptPath = ResolveConceptPath(page.SeeAlsoLinks[0]);

        // assert
        Assert.Equal(LogEntryDocumentation.ConceptPaths[page.Code], conceptPath);
        Assert.InRange(page.SeeAlsoLinks.Count, 1, 2);
        Assert.True(
            page.SeeAlsoLinks.Count == 1
            || page.SeeAlsoLinks[1].StartsWith(SpecificationUrl, StringComparison.Ordinal),
            $"The second link '{page.SeeAlsoLinks[^1]}' is not a link to the specification.");
    }

    [Fact]
    public void Page_Should_Exist_When_CodeIsNotPending()
    {
        // arrange
        var expected = LogEntryDocumentationTests.GetLogEntryCodes()
            .Except(LogEntryDocumentationTests.CodesWithPendingDocs)
            .Select(code => code.ToLowerInvariant().Replace('_', '-') + ".md")
            .ToHashSet();
        var actual = GetPageFileNames().ToHashSet();

        // act
        var missingPages = expected.Except(actual).Order(StringComparer.Ordinal).ToArray();
        var pagesWithoutCode = actual.Except(expected).Order(StringComparer.Ordinal).ToArray();

        // assert
        Assert.Empty(missingPages);
        Assert.Empty(pagesWithoutCode);
    }

    [Fact]
    public void Navigation_Should_ListEveryPage()
    {
        // arrange
        var pages = GetPageFileNames().Select(System.IO.Path.GetFileNameWithoutExtension).ToHashSet();
        var structure = StructurePathPattern()
            .Matches(File.ReadAllText(System.IO.Path.Combine(CompositionErrorPage.Directory, "structure.yaml")))
            .Select(match => match.Groups[1].Value)
            .Where(path => path != "index")
            .ToHashSet();
        var index = IndexLinkPattern()
            .Matches(File.ReadAllText(System.IO.Path.Combine(CompositionErrorPage.Directory, "index.md")))
            .Select(match => match.Groups[1].Value)
            .ToHashSet();

        // act
        var notInStructure = pages.Except(structure).Order(StringComparer.Ordinal).ToArray();
        var unknownInStructure = structure.Except(pages).Order(StringComparer.Ordinal).ToArray();
        var notInIndex = pages.Except(index).Order(StringComparer.Ordinal).ToArray();
        var unknownInIndex = index.Except(pages).Order(StringComparer.Ordinal).ToArray();

        // assert
        Assert.Empty(notInStructure);
        Assert.Empty(unknownInStructure);
        Assert.Empty(notInIndex);
        Assert.Empty(unknownInIndex);
    }

    private static IEnumerable<string> GetPageFileNames()
        => CompositionErrorPage.GetPageFiles().Select(file => System.IO.Path.GetFileName(file));

    private static string ResolveConceptPath(string link)
    {
        var parts = link.Split('#', 2);
        var file = System.IO.Path.GetFullPath(System.IO.Path.Combine(CompositionErrorPage.Directory, parts[0]));
        var path = System.IO.Path.GetRelativePath(FusionDocs.Root, file).Replace('\\', '/');

        if (path.EndsWith(".md", StringComparison.Ordinal))
        {
            path = path[..^".md".Length];
        }

        return parts.Length == 2 ? $"{path}#{parts[1]}" : path;
    }

    [GeneratedRegex(@"^\s*-\s*path:\s*(\S+)\s*$", RegexOptions.Multiline)]
    private static partial Regex StructurePathPattern();

    [GeneratedRegex(@"\]\(\./([^)#/]+)\.md\)")]
    private static partial Regex IndexLinkPattern();
}
