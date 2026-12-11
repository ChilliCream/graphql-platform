using System.Text.RegularExpressions;
using HotChocolate.Language;
using HotChocolate.Types.Mutable;
using DirectiveNames = HotChocolate.Fusion.WellKnownDirectiveNames;

namespace HotChocolate.Fusion.RouterContext;

/// <summary>
/// Detects connector mappings that read from the router context through <c>$context</c>.
/// </summary>
internal static partial class ConnectorContextReference
{
    /// <summary>
    /// Determines whether an <c>@httpSource</c>, <c>@http</c> or <c>@map</c> directive of the
    /// schema references <c>$context</c> in one of its arguments.
    /// </summary>
    public static bool Exists(MutableSchemaDefinition schema)
    {
        if (HasReferencingDirective(schema.Directives))
        {
            return true;
        }

        foreach (var type in schema.Types.OfType<MutableComplexTypeDefinition>())
        {
            foreach (var field in type.Fields.AsEnumerable())
            {
                if (HasReferencingDirective(field.Directives))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasReferencingDirective(DirectiveCollection directives)
    {
        foreach (var directive in directives)
        {
            if (IsReferencingDirective(directive))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsReferencingDirective(Directive directive)
        => directive.Name is DirectiveNames.HttpSource or DirectiveNames.Http or DirectiveNames.Map
            && directive.Arguments.Any(static a => IsReferencingValue(a.Value));

    private static bool IsReferencingValue(IValueNode value)
        => value switch
        {
            StringValueNode text => ContextReference().IsMatch(text.Value),
            ListValueNode list => list.Items.Any(IsReferencingValue),
            ObjectValueNode obj => obj.Fields.Any(static f => IsReferencingValue(f.Value)),
            _ => false
        };

    [GeneratedRegex(@"\$context(?![A-Za-z0-9_])")]
    private static partial Regex ContextReference();
}
