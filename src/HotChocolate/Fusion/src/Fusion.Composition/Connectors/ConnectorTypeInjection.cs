using HotChocolate.Fusion.Definitions;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Connectors;

/// <summary>
/// Determines which built-in connector types a source schema receives before it is parsed.
/// </summary>
internal static class ConnectorTypeInjection
{
    private static readonly string[] s_reservedTypeNames =
    [
        WellKnownTypeNames.HttpMethod,
        WellKnownTypeNames.HttpHeaderInput,
        WellKnownTypeNames.ConnectorErrorsInput
    ];

    /// <summary>
    /// Adds new instances of the built-in connector enum and input types that the source schema
    /// does not declare itself, and binds new <c>@http</c> and <c>@httpSource</c> definitions to
    /// them.
    /// </summary>
    /// <param name="schema">
    /// The schema that is about to be parsed.
    /// </param>
    /// <param name="sourceSchemaText">
    /// The source schema text and its optional extensions.
    /// </param>
    public static void AddTypes(MutableSchemaDefinition schema, SourceSchemaText sourceSchemaText)
    {
        ArgumentNullException.ThrowIfNull(schema);

        if (!schema.Types.TryGetType<MutableScalarTypeDefinition>(SpecScalarNames.String.Name, out var stringType))
        {
            stringType = BuiltIns.String.Create();
        }

        var httpMethodType = new HttpMethodMutableEnumTypeDefinition();
        var httpHeaderInputType = new HttpHeaderInputMutableInputObjectTypeDefinition(stringType);
        var connectorErrorsInputType = new ConnectorErrorsInputMutableInputObjectTypeDefinition(stringType);

        ITypeDefinition[] connectorTypes = [httpMethodType, httpHeaderInputType, connectorErrorsInputType];
        var sourceText = sourceSchemaText.SourceText;
        var extensionsText = sourceSchemaText.ExtensionsSourceText;
        HashSet<string>? declared = null;

        foreach (var type in connectorTypes)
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

            schema.Types.Add(type);
        }

        schema.DirectiveDefinitions.Remove(WellKnownDirectiveNames.Http);
        schema.DirectiveDefinitions.Remove(WellKnownDirectiveNames.HttpSource);
        schema.DirectiveDefinitions.Add(
            new HttpMutableDirectiveDefinition(
                stringType,
                httpMethodType,
                httpHeaderInputType,
                connectorErrorsInputType));
        schema.DirectiveDefinitions.Add(
            new HttpSourceMutableDirectiveDefinition(
                stringType,
                httpHeaderInputType,
                connectorErrorsInputType));
    }

    /// <summary>
    /// Gets the names of the types the source schema declares itself under a name that the
    /// built-in connector types reserve.
    /// </summary>
    /// <param name="schema">
    /// The parsed source schema.
    /// </param>
    /// <returns>
    /// The reserved names the schema declares, in a stable order.
    /// </returns>
    public static IReadOnlyList<string> GetDeclaredReservedTypeNames(MutableSchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(schema);

        List<string>? declared = null;

        foreach (var name in s_reservedTypeNames)
        {
            if (schema.Types.TryGetType(name, out var type)
                && !FusionBuiltIns.IsBuiltInConnectorType(type))
            {
                declared ??= [];
                declared.Add(name);
            }
        }

        return declared ?? (IReadOnlyList<string>)[];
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

        if (ConnectorSchemaDetector.AppliesHttpDirectives(schema))
        {
            return;
        }

        RemoveTypes(schema);
    }

    /// <summary>
    /// Removes the built-in connector types from the schema, so they do not take part in
    /// validation across source schemas. The directive applications that use them stay. Types the
    /// source schema declares itself are kept.
    /// </summary>
    /// <param name="schema">
    /// The validated source schema.
    /// </param>
    public static void RemoveTypes(MutableSchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(schema);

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
