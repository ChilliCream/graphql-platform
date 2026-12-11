using HotChocolate.Fusion.RouterContext;
using HotChocolate.Language;
using HotChocolate.Types.Mutable;
using HotChocolate.Types.Mutable.Serialization;
using ArgumentNames = HotChocolate.Fusion.WellKnownArgumentNames;
using DirectiveNames = HotChocolate.Fusion.WellKnownDirectiveNames;

namespace HotChocolate.Fusion;

internal sealed partial class SourceSchemaMerger
{
    /// <summary>
    /// Writes the input types of the router context into the merged schema. Each type is marked
    /// <c>@fusion__inaccessible</c> and each field carries the binding directive of its source.
    /// </summary>
    private void AddFusionRouterContext(MutableSchemaDefinition mergedSchema)
    {
        if (_routerContext is null)
        {
            return;
        }

        var inaccessibleTypeNames = _routerContext.ScalarNames
            .Concat(_routerContext.Types.Select(static t => t.Name))
            .ToHashSet(StringComparer.Ordinal);
        var definitions = new List<IDefinitionNode>();

        foreach (var scalarName in _routerContext.ScalarNames)
        {
            definitions.Add(
                new ScalarTypeDefinitionNode(
                    new NameNode(scalarName),
                    null,
                    [new DirectiveNode(DirectiveNames.FusionInaccessible)]));
        }

        foreach (var type in _routerContext.Types)
        {
            definitions.Add(
                new InputObjectTypeDefinitionNode(
                    null,
                    new NameNode(type.Name),
                    null,
                    [new DirectiveNode(DirectiveNames.FusionInaccessible)],
                    [.. type.Fields.Select(f => CreateRouterContextField(f, inaccessibleTypeNames))]));
        }

        SchemaParser.Parse(mergedSchema, new DocumentNode(definitions));
    }

    private static InputValueDefinitionNode CreateRouterContextField(
        RouterContextField field,
        HashSet<string> inaccessibleTypeNames)
    {
        List<DirectiveNode> directives = [];

        // A field can only reference an inaccessible type when it is inaccessible itself.
        if (inaccessibleTypeNames.Contains(field.Type.NamedType().Name.Value))
        {
            directives.Add(new DirectiveNode(DirectiveNames.FusionInaccessible));
        }

        if (field.Binding is { } binding)
        {
            directives.Add(CreateRouterContextBindingDirective(binding));
        }

        return new InputValueDefinitionNode(
            null,
            new NameNode(field.Name),
            null,
            field.Type,
            field.DefaultValue,
            directives);
    }

    private static DirectiveNode CreateRouterContextBindingDirective(RouterContextBinding binding)
    {
        switch (binding.Kind)
        {
            case RouterContextBindingKind.Settings:
                List<ArgumentNode> arguments = [new(ArgumentNames.Path, binding.Value!)];

                if (binding.SettingsSourceSchemaName is { } schemaName)
                {
                    arguments.Add(new ArgumentNode(ArgumentNames.Schema, schemaName));
                }

                return new DirectiveNode(DirectiveNames.FusionFromSettings, arguments);

            case RouterContextBindingKind.EnvironmentVariable:
                return new DirectiveNode(
                    DirectiveNames.FusionFromEnvironmentVariable,
                    new ArgumentNode(ArgumentNames.Name, binding.Value!));

            case RouterContextBindingKind.RouterContext:
                return new DirectiveNode(
                    DirectiveNames.FusionFromRouterContext,
                    new ArgumentNode(ArgumentNames.Path, binding.Value!));

            case RouterContextBindingKind.HttpContext:
                return new DirectiveNode(DirectiveNames.FusionFromHttpContext);

            default:
                throw new InvalidOperationException(
                    $"The router context binding kind '{binding.Kind}' is invalid.");
        }
    }
}
