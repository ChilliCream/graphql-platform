using HotChocolate.Fusion.Definitions;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Connectors;

/// <summary>
/// Detects whether a source schema is a connector schema authored with the native connector
/// directives.
/// </summary>
internal static class ConnectorSchemaDetector
{
    /// <summary>
    /// Determines whether the schema applies <c>@httpSource</c> to the schema or <c>@http</c> to a
    /// field, or applies the built-in <c>@map</c> to a field. A <c>@map</c> directive that the
    /// schema defines itself with a different signature does not count.
    /// </summary>
    /// <param name="schema">
    /// The source schema to inspect.
    /// </param>
    /// <returns>
    /// <c>true</c> when the schema applies at least one of the connector directives;
    /// otherwise, <c>false</c>.
    /// </returns>
    public static bool IsConnectorSchema(MutableSchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(schema);

        if (AppliesHttpDirectives(schema))
        {
            return true;
        }

        if (!schema.DirectiveDefinitions.TryGetDirective(WellKnownDirectiveNames.Map, out var mapDefinition)
            || mapDefinition is not MapMutableDirectiveDefinition)
        {
            return false;
        }

        foreach (var type in schema.Types)
        {
            if (type is not MutableComplexTypeDefinition complexType)
            {
                continue;
            }

            foreach (var field in complexType.Fields)
            {
                if (field.Directives.ContainsName(WellKnownDirectiveNames.Map))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Determines whether the schema applies <c>@httpSource</c> to the schema or <c>@http</c> to a
    /// field.
    /// </summary>
    /// <param name="schema">
    /// The source schema to inspect.
    /// </param>
    /// <returns>
    /// <c>true</c> when the schema applies at least one of the HTTP directives;
    /// otherwise, <c>false</c>.
    /// </returns>
    public static bool AppliesHttpDirectives(MutableSchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(schema);

        if (schema.Directives.ContainsName(WellKnownDirectiveNames.HttpSource))
        {
            return true;
        }

        foreach (var type in schema.Types)
        {
            if (type is not MutableComplexTypeDefinition complexType)
            {
                continue;
            }

            foreach (var field in complexType.Fields)
            {
                if (field.Directives.ContainsName(WellKnownDirectiveNames.Http))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
