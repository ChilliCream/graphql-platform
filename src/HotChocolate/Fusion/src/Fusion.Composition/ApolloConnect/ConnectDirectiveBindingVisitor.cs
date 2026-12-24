using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.ApolloConnect;

/// <summary>
/// Rebinds references to linked Apollo directive and input type definitions.
/// </summary>
internal sealed class ConnectDirectiveBindingVisitor(
    MutableSchemaDefinition schema,
    HashSet<string> boundTypes)
    : MutableSchemaDefinitionVisitor<IReadOnlyDictionary<string, MutableDirectiveDefinition>>
{
    public override void VisitSchema(
        MutableSchemaDefinition schema,
        IReadOnlyDictionary<string, MutableDirectiveDefinition> definitions)
    {
        VisitDirectives(schema.Directives, definitions);
        base.VisitSchema(schema, definitions);
    }

    public override void VisitInputField(
        MutableInputFieldDefinition field,
        IReadOnlyDictionary<string, MutableDirectiveDefinition> definitions)
    {
        field.Type = ResolveInputType(field.Type);
        base.VisitInputField(field, definitions);
    }

    private IInputType ResolveInputType(IInputType type)
        => type switch
        {
            MissingType missing when boundTypes.Contains(missing.Name)
                && schema.Types.TryGetType(missing.Name, out var resolved)
                && resolved is IInputType input => input,
            NonNullType { NullableType: IInputType inner } =>
                new NonNullType(ResolveInputType(inner)),
            ListType { ElementType: IInputType element } => new ListType(ResolveInputType(element)),
            _ => type
        };

    public override void VisitDirectives(
        DirectiveCollection directives,
        IReadOnlyDictionary<string, MutableDirectiveDefinition> definitions)
    {
        for (var i = 0; i < directives.Count; i++)
        {
            var directive = directives[i];
            if (directive.Definition is MissingDirectiveDefinition
                && definitions.TryGetValue(directive.Name, out var definition))
            {
                directives[i] = new Directive(definition, directive.Arguments);
            }
        }
    }
}
