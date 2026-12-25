using System.Text.RegularExpressions;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A C# block of a guide page.
/// </summary>
/// <param name="Code">The text of the block.</param>
/// <param name="Line">The line of the page on which the code starts.</param>
/// <param name="Syntax">The tab that holds the block, <c>Linq</c> or <c>Fluent</c>, or an empty string.</param>
/// <param name="IsDont">Whether the page shows the block as something not to do.</param>
/// <param name="Ids">The diagnostics that the page names for the block, in its title or in a comment.</param>
internal sealed partial record GuideExample(string Code, int Line, string Syntax, bool IsDont, string[] Ids)
{
    public static IReadOnlyList<GuideExample> ReadAll(string markdown)
    {
        var examples = new List<GuideExample>();
        var syntax = "";
        string? dont = null;
        var lines = markdown.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            switch (lines[i].Trim())
            {
                case "<Linq>":
                    syntax = "Linq";
                    break;

                case "<Fluent>":
                    syntax = "Fluent";
                    break;

                case "</Linq>" or "</Fluent>":
                    syntax = "";
                    break;

                case "</Dont>":
                    dont = null;
                    break;

                case "```csharp":
                    var end = Array.IndexOf(lines, "```", i);
                    var code = string.Join('\n', lines[(i + 1)..end]);
                    var ids = Id().Matches(dont ?? "").Concat(Marker().Matches(code)).Select(match => match.Groups["id"].Value);
                    examples.Add(new(code, i + 2, syntax, dont is not null, [.. ids.Distinct().Order(StringComparer.Ordinal)]));
                    i = end;
                    break;

                case var tag when tag.StartsWith("<Dont ", StringComparison.Ordinal):
                    dont = tag;
                    break;
            }
        }

        return examples;
    }

    /// <summary>
    /// Finds the comment <c>// FOAMnnn</c> with which a page marks the line that a diagnostic points to.
    /// </summary>
    [GeneratedRegex(@"// (?<id>FOAM\d{3})$", RegexOptions.Multiline)]
    public static partial Regex Marker();

    [GeneratedRegex(@"(?<id>FOAM\d{3})")]
    private static partial Regex Id();
}
