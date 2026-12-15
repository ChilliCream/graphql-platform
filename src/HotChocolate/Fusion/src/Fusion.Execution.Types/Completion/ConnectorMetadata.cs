using System.Collections.Immutable;
using HotChocolate.Fusion.Types.Directives;
using HotChocolate.Fusion.Types.Metadata;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Types.Completion;

internal sealed record ConnectorMetadata(
    ImmutableDictionary<string, ConnectorDefinition> Connectors,
    ImmutableDictionary<(string Origin, string Name), HttpSourceDefinition> HttpSources,
    RouterContextDefinition? RouterContext)
{
    public static ConnectorMetadata Parse(
        DocumentNode document,
        ImmutableDictionary<string, SourceSchemaInfo> sourceSchemas)
    {
        var connectors = ImmutableDictionary.CreateBuilder<string, ConnectorDefinition>(StringComparer.Ordinal);
        var httpSources = ImmutableDictionary.CreateBuilder<(string, string), HttpSourceDefinition>();

        foreach (var definition in document.Definitions)
        {
            switch (definition)
            {
                case SchemaDefinitionNode schema:
                    ReadHttpSources(schema.Directives);
                    break;
                case SchemaExtensionNode extension:
                    ReadHttpSources(extension.Directives);
                    break;
                case ObjectTypeDefinitionNode type:
                    ReadConnectors(type.Name.Value, type.Directives, type.Fields);
                    break;
                case InterfaceTypeDefinitionNode type:
                    ReadConnectors(type.Name.Value, type.Directives, type.Fields);
                    break;
                case UnionTypeDefinitionNode type:
                    ReadConnectors(type.Name.Value, type.Directives, []);
                    break;
            }
        }

        return new ConnectorMetadata(connectors.ToImmutable(), httpSources.ToImmutable(), ReadRouterContext(document));

        void ReadHttpSources(IReadOnlyList<DirectiveNode> directives)
        {
            foreach (var directive in directives)
            {
                if (HttpSourceDirectiveParser.CanParse(directive))
                {
                    var source = HttpSourceDirectiveParser.Parse(directive);
                    httpSources.TryAdd((source.Origin, source.Name), source);
                }
            }
        }

        void ReadConnectors(
            string typeName,
            IReadOnlyList<DirectiveNode> typeDirectives,
            IReadOnlyList<FieldDefinitionNode> fields)
        {
            foreach (var directive in typeDirectives)
            {
                if (HttpDirectiveParser.CanParse(directive))
                {
                    Add(HttpDirectiveParser.Parse(directive, typeName, sourceSchemas), new SchemaCoordinate(typeName));
                }
            }

            foreach (var field in fields)
            {
                foreach (var directive in field.Directives)
                {
                    if (HttpDirectiveParser.CanParse(directive))
                    {
                        Add(
                            HttpDirectiveParser.Parse(directive, $"{typeName}.{field.Name.Value}", sourceSchemas),
                            new SchemaCoordinate(typeName, field.Name.Value));
                    }
                    else if (MapDirectiveParser.CanParse(directive))
                    {
                        Add(
                            MapDirectiveParser.Parse(directive, $"{typeName}.{field.Name.Value}", sourceSchemas),
                            new SchemaCoordinate(typeName, field.Name.Value));
                    }
                }
            }
        }

        void Add(ConnectorDefinition connector, SchemaCoordinate attachment)
        {
            var name = connector.SourceSchema.Name;

            if (!connectors.TryGetValue(name, out var existing))
            {
                connector.SetAttachment(attachment);
                connectors.Add(name, connector);
            }
            else if (!existing.HasAmbiguousAttachment)
            {
                existing.SetAttachment(null);
            }
        }
    }

    private static RouterContextDefinition? ReadRouterContext(DocumentNode document)
    {
        var types = document.Definitions
            .OfType<InputObjectTypeDefinitionNode>()
            .Where(type => type.Directives.Any(d => d.Name.Value == FusionBuiltIns.Inaccessible))
            .ToDictionary(type => type.Name.Value, StringComparer.Ordinal);

        if (!types.TryGetValue("RouterContext", out var root))
        {
            return null;
        }

        var scalars = document.Definitions
            .OfType<ScalarTypeDefinitionNode>()
            .Where(type => type.Directives.Any(d => d.Name.Value == FusionBuiltIns.Inaccessible))
            .ToDictionary(type => type.Name.Value, StringComparer.Ordinal);
        var reachable =
            ImmutableDictionary.CreateBuilder<string, InputObjectTypeDefinitionNode>(StringComparer.Ordinal);
        var reachableScalars =
            ImmutableDictionary.CreateBuilder<string, ScalarTypeDefinitionNode>(StringComparer.Ordinal);
        var pending = new Stack<InputObjectTypeDefinitionNode>();
        pending.Push(root);

        while (pending.TryPop(out var current))
        {
            if (!reachable.TryAdd(current.Name.Value, current))
            {
                continue;
            }

            foreach (var field in current.Fields)
            {
                var name = field.Type.NamedType().Name.Value;
                if (types.TryGetValue(name, out var next))
                {
                    pending.Push(next);
                }
                else if (scalars.TryGetValue(name, out var scalar))
                {
                    reachableScalars.TryAdd(name, scalar);
                }
            }
        }

        return new RouterContextDefinition(root, reachable.ToImmutable())
        {
            ScalarTypes = reachableScalars.ToImmutable()
        };
    }
}
