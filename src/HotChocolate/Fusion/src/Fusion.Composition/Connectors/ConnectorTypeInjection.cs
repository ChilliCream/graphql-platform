using System.Collections.Immutable;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Connectors;

/// <summary>
/// Determines which built-in connector types a source schema receives before it is parsed.
/// </summary>
internal static class ConnectorTypeInjection
{
    /// <summary>
    /// Gets the built-in connector enum and input types that the source schema does not declare
    /// itself.
    /// </summary>
    /// <param name="sourceSchemaText">
    /// The source schema text and its optional extensions.
    /// </param>
    /// <returns>
    /// The built-in types to add to the schema.
    /// </returns>
    public static ImmutableArray<ITypeDefinition> GetRequiredTypes(SourceSchemaText sourceSchemaText)
    {
        var sourceText = sourceSchemaText.SourceText;
        var extensionsText = sourceSchemaText.ExtensionsSourceText;
        HashSet<string>? declared = null;
        var required = ImmutableArray.CreateBuilder<ITypeDefinition>();

        foreach (var type in FusionBuiltIns.ConnectorTypes)
        {
            // Parsing is only needed when the text can declare the type.
            if (MentionsName(sourceText, extensionsText, type.Name))
            {
                declared ??= GetDeclaredTypeNames(sourceText, extensionsText);

                if (declared.Contains(type.Name))
                {
                    continue;
                }
            }

            required.Add(type);
        }

        return required.ToImmutable();
    }

    /// <summary>
    /// Removes the built-in connector types from a schema that applies neither <c>@httpSource</c>
    /// nor <c>@http</c>. Types the source schema declares itself are kept.
    /// </summary>
    /// <param name="schema">
    /// The enriched source schema.
    /// </param>
    public static void RemoveUnusedTypes(MutableSchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(schema);

        if (schema.Directives.ContainsName(WellKnownDirectiveNames.HttpSource))
        {
            return;
        }

        foreach (var type in schema.Types)
        {
            if (type is MutableComplexTypeDefinition complexType)
            {
                foreach (var field in complexType.Fields)
                {
                    if (field.Directives.ContainsName(WellKnownDirectiveNames.Http))
                    {
                        return;
                    }
                }
            }
        }

        var typesToRemove = schema.Types.Where(FusionBuiltIns.IsBuiltInConnectorType).ToArray();

        foreach (var type in typesToRemove)
        {
            schema.Types.Remove(type);
        }
    }

    private static bool MentionsName(string sourceText, string? extensionsText, string name)
        => sourceText.Contains(name, StringComparison.Ordinal)
            || (extensionsText?.Contains(name, StringComparison.Ordinal) ?? false);

    private static HashSet<string> GetDeclaredTypeNames(string sourceText, string? extensionsText)
    {
        var declared = new HashSet<string>(StringComparer.Ordinal);

        CollectDeclaredTypeNames(sourceText, declared);

        if (extensionsText is not null)
        {
            CollectDeclaredTypeNames(extensionsText, declared);
        }

        return declared;
    }

    private static void CollectDeclaredTypeNames(string sourceText, HashSet<string> declared)
    {
        DocumentNode document;

        try
        {
            document = Utf8GraphQLParser.Parse(sourceText);
        }
        catch (SyntaxException)
        {
            // Leave malformed text for the main parser to report.
            return;
        }

        foreach (var definition in document.Definitions)
        {
            if (definition is ITypeDefinitionNode typeDefinition)
            {
                declared.Add(typeDefinition.Name.Value);
            }
        }
    }
}
