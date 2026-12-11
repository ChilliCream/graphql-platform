using HotChocolate.Language;

namespace HotChocolate.Fusion.Connectors;

/// <summary>
/// Finds the <c>@map</c> and <c>@batch</c> directive definitions that a source schema declares
/// itself with a signature that differs from the built-in definition.
/// </summary>
internal static class ConnectorDirectiveRedefinitions
{
    private static readonly string[] s_directiveNames =
        [WellKnownDirectiveNames.Map, WellKnownDirectiveNames.Batch];

    /// <summary>
    /// Gets the names of the <c>@map</c> and <c>@batch</c> directives that the source schema
    /// declares with arguments or locations that differ from the built-in definition. A
    /// declaration that matches the built-in definition is not reported.
    /// </summary>
    /// <param name="sourceSchemaText">
    /// The source schema text and its optional extensions.
    /// </param>
    /// <returns>
    /// The names of the redefined directives in a stable order.
    /// </returns>
    public static IReadOnlyList<string> GetRedefinedNames(SourceSchemaText sourceSchemaText)
    {
        var sourceText = sourceSchemaText.SourceText;
        var extensionsText = sourceSchemaText.ExtensionsSourceText;
        List<string>? redefined = null;

        foreach (var name in s_directiveNames)
        {
            // Parsing is only needed when the text can declare the directive.
            if (!MentionsName(sourceText, extensionsText, name))
            {
                continue;
            }

            if (IsRedefined(sourceText, name)
                || (extensionsText is not null && IsRedefined(extensionsText, name)))
            {
                redefined ??= [];
                redefined.Add(name);
            }
        }

        return redefined ?? (IReadOnlyList<string>)[];
    }

    private static bool MentionsName(string sourceText, string? extensionsText, string name)
        => sourceText.Contains(name, StringComparison.Ordinal)
            || (extensionsText?.Contains(name, StringComparison.Ordinal) ?? false);

    private static bool IsRedefined(string sourceText, string name)
    {
        DocumentNode document;

        try
        {
            document = Utf8GraphQLParser.Parse(sourceText);
        }
        catch (SyntaxException)
        {
            // Leave malformed text for the main parser to report.
            return false;
        }

        var builtIn = FusionBuiltIns.SourceSchemaDirectives[name].ToSyntaxNode();

        foreach (var definition in document.Definitions)
        {
            if (definition is DirectiveDefinitionNode declared
                && declared.Name.Value == name
                && !HasSameSignature(declared, builtIn))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasSameSignature(DirectiveDefinitionNode declared, DirectiveDefinitionNode builtIn)
    {
        if (declared.IsRepeatable != builtIn.IsRepeatable
            || declared.Locations.Count != builtIn.Locations.Count
            || declared.Arguments.Count != builtIn.Arguments.Count)
        {
            return false;
        }

        foreach (var location in builtIn.Locations)
        {
            if (!declared.Locations.Any(l => l.Value == location.Value))
            {
                return false;
            }
        }

        foreach (var argument in builtIn.Arguments)
        {
            var match = declared.Arguments.FirstOrDefault(a => a.Name.Value == argument.Name.Value);

            if (match is null
                || match.Type.ToString() != argument.Type.ToString()
                || match.DefaultValue?.ToString() != argument.DefaultValue?.ToString())
            {
                return false;
            }
        }

        return true;
    }
}
