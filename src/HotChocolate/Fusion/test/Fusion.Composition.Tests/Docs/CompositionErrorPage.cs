using System.Text.RegularExpressions;

namespace HotChocolate.Fusion.Docs;

/// <summary>
/// A composition error page of the Fusion docs, parsed into its frontmatter, the source schemas
/// and messages of its example, the source schemas of its fix and the links of its see also list.
/// </summary>
internal sealed partial class CompositionErrorPage
{
    private const string Fence = "```";
    private const string SourceSchemaPrefix = "# Source schema: ";

    private CompositionErrorPage(
        string code,
        string title,
        string description,
        IReadOnlyList<string> sections,
        IReadOnlyList<SourceSchemaText> exampleSchemas,
        string? expectedMessages,
        IReadOnlyList<SourceSchemaText> fixSchemas,
        IReadOnlyList<string> seeAlsoLinks)
    {
        Code = code;
        Title = title;
        Description = description;
        Sections = sections;
        ExampleSchemas = exampleSchemas;
        ExpectedMessages = expectedMessages;
        FixSchemas = fixSchemas;
        SeeAlsoLinks = seeAlsoLinks;
    }

    /// <summary>
    /// Gets the code the page documents, derived from its file name.
    /// </summary>
    public string Code { get; }

    public string Title { get; }

    public string Description { get; }

    /// <summary>
    /// Gets the titles of the top-level sections in the order they appear.
    /// </summary>
    public IReadOnlyList<string> Sections { get; }

    public IReadOnlyList<SourceSchemaText> ExampleSchemas { get; }

    /// <summary>
    /// Gets the content of the <c>text</c> fence of the example, or <c>null</c> when there is none.
    /// </summary>
    public string? ExpectedMessages { get; }

    public IReadOnlyList<SourceSchemaText> FixSchemas { get; }

    public IReadOnlyList<string> SeeAlsoLinks { get; }

    public static string Directory { get; } = System.IO.Path.Combine(FusionDocs.Root, "composition-errors");

    public static IEnumerable<string> GetPageFiles()
        => System.IO.Directory.GetFiles(Directory, "*.md")
            .Where(file => System.IO.Path.GetFileName(file) != "index.md")
            .Order(StringComparer.Ordinal);

    /// <summary>
    /// Gets the code a page file documents: its file name in upper case with <c>_</c> for <c>-</c>.
    /// </summary>
    public static string GetCode(string fileName)
        => System.IO.Path.GetFileNameWithoutExtension(fileName).ToUpperInvariant().Replace('-', '_');

    public static CompositionErrorPage Load(string fileName)
    {
        var lines = File.ReadAllLines(System.IO.Path.Combine(Directory, fileName));
        var code = GetCode(fileName);
        var frontmatter = ReadFrontmatter(lines, out var bodyStart);
        var sections = new List<string>();
        var fences = new Dictionary<string, List<(string Language, string Content)>>();
        var seeAlsoLinks = new List<string>();
        string? section = null;

        for (var i = bodyStart; i < lines.Length; i++)
        {
            var line = lines[i];

            if (line.StartsWith(Fence, StringComparison.Ordinal))
            {
                var language = line[Fence.Length..].Trim();
                var content = new List<string>();

                for (i++; i < lines.Length && !lines[i].StartsWith(Fence, StringComparison.Ordinal); i++)
                {
                    content.Add(lines[i]);
                }

                if (section is not null)
                {
                    fences[section].Add((language, string.Join('\n', content)));
                }

                continue;
            }

            if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                section = line[2..].Trim();
                sections.Add(section);
                fences.TryAdd(section, []);
                continue;
            }

            if (section == "See also" && line.StartsWith("- ", StringComparison.Ordinal))
            {
                var match = LinkPattern().Match(line);

                if (match.Success)
                {
                    seeAlsoLinks.Add(match.Groups[1].Value);
                }
            }
        }

        var example = fences.GetValueOrDefault("Example") ?? [];
        var fix = fences.GetValueOrDefault("Fix") ?? [];

        return new CompositionErrorPage(
            code,
            frontmatter.GetValueOrDefault("title") ?? string.Empty,
            frontmatter.GetValueOrDefault("description") ?? string.Empty,
            sections,
            ReadSourceSchemas(example),
            example.Where(f => f.Language == "text").Select(f => f.Content).FirstOrDefault(),
            ReadSourceSchemas(fix),
            seeAlsoLinks);
    }

    private static Dictionary<string, string> ReadFrontmatter(string[] lines, out int bodyStart)
    {
        var values = new Dictionary<string, string>();
        bodyStart = 0;

        if (lines.Length == 0 || lines[0] != "---")
        {
            return values;
        }

        for (var i = 1; i < lines.Length; i++)
        {
            if (lines[i] == "---")
            {
                bodyStart = i + 1;
                break;
            }

            var separator = lines[i].IndexOf(':');

            if (separator > 0)
            {
                values[lines[i][..separator].Trim()] = lines[i][(separator + 1)..].Trim().Trim('"');
            }
        }

        return values;
    }

    private static List<SourceSchemaText> ReadSourceSchemas(
        List<(string Language, string Content)> fences)
        => fences
            .Where(f => f.Language == "graphql" && f.Content.StartsWith(SourceSchemaPrefix, StringComparison.Ordinal))
            .Select(f => new SourceSchemaText(ReadSourceSchemaName(f.Content), f.Content))
            .ToList();

    private static string ReadSourceSchemaName(string content)
    {
        var end = content.IndexOf('\n');
        return content[SourceSchemaPrefix.Length..(end < 0 ? content.Length : end)].Trim();
    }

    [GeneratedRegex(@"\]\(([^)]+)\)")]
    private static partial Regex LinkPattern();
}
