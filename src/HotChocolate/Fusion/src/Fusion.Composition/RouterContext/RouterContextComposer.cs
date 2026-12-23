using System.Collections.Immutable;
using System.Globalization;
using HotChocolate.Fusion.ApolloConnect;
using HotChocolate.Fusion.Errors;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Logging.Contracts;
using HotChocolate.Fusion.Results;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using HotChocolate.Types.Mutable.Serialization;
using static HotChocolate.Fusion.Logging.LogEntryHelper;
using DirectiveNames = HotChocolate.Fusion.WellKnownDirectiveNames;

namespace HotChocolate.Fusion.RouterContext;

/// <summary>
/// Merges the built-in default router context, the definitions of the gateway owner and the
/// router context contributions of the source schemas into one <see cref="RouterContextDefinition"/>.
/// The contributions are removed from the source schemas.
/// </summary>
internal sealed class RouterContextComposer
{
    private static readonly string[] s_bindingDirectiveNames =
    [
        DirectiveNames.FromSettings,
        DirectiveNames.FromEnvironmentVariable,
        DirectiveNames.FromRouterContext,
        DirectiveNames.FromHttpContext
    ];

    private readonly IEnumerable<MutableSchemaDefinition> _sourceSchemas;
    private readonly string? _gatewaySourceText;
    private readonly ScopedCompositionLog _log;

    public RouterContextComposer(
        IEnumerable<MutableSchemaDefinition> sourceSchemas,
        string? gatewaySourceText,
        ICompositionLog log)
    {
        ArgumentNullException.ThrowIfNull(sourceSchemas);
        ArgumentNullException.ThrowIfNull(log);

        _sourceSchemas = sourceSchemas;
        _gatewaySourceText = gatewaySourceText;
        _log = new ScopedCompositionLog(log);
    }

    public CompositionResult<RouterContextDefinition> Compose()
    {
        var contributions = new List<Contribution>();

        var builtIn = ParseDefinitions("built-in", RouterContextBuiltIns.DefaultSourceText);

        if (builtIn is null)
        {
            return ErrorHelper.RouterContextCompositionFailed();
        }

        MutableSchemaDefinition? gateway = null;

        if (!string.IsNullOrWhiteSpace(_gatewaySourceText))
        {
            gateway = ParseDefinitions("gateway", _gatewaySourceText);

            if (gateway is null)
            {
                return ErrorHelper.RouterContextCompositionFailed();
            }
        }

        var sourceSchemas = _sourceSchemas.ToArray();
        var rootName = GetRootName(sourceSchemas, gateway);
        Collect(builtIn, RouterContextOwner.BuiltIn, rootName, contributions, remove: false);

        if (gateway is not null)
        {
            Collect(gateway, RouterContextOwner.Gateway, rootName, contributions, remove: false);
        }

        foreach (var schema in sourceSchemas)
        {
            Collect(schema, RouterContextOwner.SourceSchema(schema.Name), rootName, contributions, remove: true);
        }

        var types = Merge(rootName, contributions, out var accepted);
        ValidateUnboundFields(accepted);

        var scalarNames = builtIn.Types
            .OfType<MutableScalarTypeDefinition>()
            .Select(static t => t.Name)
            .ToImmutableArray();

        var isUsed = accepted.Exists(static c => c.Owner.Kind is not RouterContextOwnerKind.BuiltIn)
            || _sourceSchemas.Any(ConnectorContextReference.Exists);

        if (isUsed)
        {
            ValidateTypeNames(types.Keys.Concat(scalarNames));
        }

        if (_log.HasErrors)
        {
            return ErrorHelper.RouterContextCompositionFailed();
        }

        return new RouterContextDefinition(
            [.. types.Values.Select(static t => t.ToType())],
            scalarNames,
            isUsed);
    }

    public CompositionResult<RouterContextDefinition> AddTranslatedFields(
        RouterContextDefinition definition)
    {
        var additions = new Dictionary<string, RouterContextField>(StringComparer.Ordinal);
        var readsContext = false;
        foreach (var schema in _sourceSchemas)
        {
            if (schema.Features.Get<ConnectRouterContext>() is not { } context)
            {
                continue;
            }

            readsContext |= !definition.IsUsed && ConnectorContextReference.Exists(schema);
            foreach (var field in context.Fields)
            {
                var existing = definition.Root.Fields.FirstOrDefault(
                    existing => existing.Name == field.Name);
                if (existing is not null
                    || (additions.TryGetValue(field.Name, out existing)
                        && !SameBinding(existing, field)))
                {
                    _log.Write(
                        LogEntryHelper.ConnectRouterContextCollision(
                            field.Name, existing.Owner.Name, schema));
                    continue;
                }

                additions.TryAdd(field.Name, field);
            }
        }

        if (additions.Count == 0 && !readsContext && !_log.HasErrors)
        {
            return definition;
        }

        var scalarNames = definition.ScalarNames;
        var usesAny = additions.Values.Any(static field =>
            field.Type.NamedType().Name.Value == ConnectRouterContext.AnyType);
        if (usesAny)
        {
            scalarNames = scalarNames.Add(ConnectRouterContext.AnyType);
        }

        ValidateTypeNames(definition.IsUsed
            ? (usesAny ? [ConnectRouterContext.AnyType] : [])
            : definition.Types.Select(static type => type.Name).Concat(scalarNames));
        if (_log.HasErrors)
        {
            return ErrorHelper.RouterContextCompositionFailed();
        }

        var root = definition.Root with
        {
            Fields = definition.Root.Fields.AddRange(additions.Values)
        };
        return new RouterContextDefinition(
            definition.Types.SetItem(0, root), scalarNames, isUsed: true)
        {
            GeneratedFields = additions.Values.ToHashSet<RouterContextField>(
                ReferenceEqualityComparer.Instance)
        };

        static bool SameBinding(RouterContextField left, RouterContextField right)
            => left.Type.NamedType().Name.Value == right.Type.NamedType().Name.Value
                && left.Binding?.Kind == right.Binding?.Kind
                && left.Binding?.Value == right.Binding?.Value
                && left.Binding?.SettingsSourceSchemaName
                    == right.Binding?.SettingsSourceSchemaName;
    }

    private static string GetRootName(
        MutableSchemaDefinition[] sourceSchemas,
        MutableSchemaDefinition? gateway)
    {
        var name = RouterContextBuiltIns.RootName;

        for (var suffix = 1;
            gateway?.Types.ContainsName(name) == true || sourceSchemas.Any(s => s.Types.ContainsName(name));
            suffix++)
        {
            name = RouterContextBuiltIns.RootName + suffix.ToString(CultureInfo.InvariantCulture);
        }

        return name;
    }

    private MutableSchemaDefinition? ParseDefinitions(string name, string sourceText)
    {
        var schema = new MutableSchemaDefinition { Name = name };

        foreach (var directiveName in s_bindingDirectiveNames.Append(DirectiveNames.RouterContext))
        {
            schema.DirectiveDefinitions.Add(FusionBuiltIns.SourceSchemaDirectives[directiveName]);
        }

        try
        {
            SchemaParser.Parse(
                schema,
                sourceText,
                new SchemaParserOptions
                {
                    IgnoreExistingTypes = true,
                    IgnoreExistingDirectives = true
                });
        }
        catch (Exception ex)
        {
            _log.Write(RouterContextInvalidGraphQL(ex.Message, schema));
            return null;
        }

        return schema;
    }

    private void Collect(
        MutableSchemaDefinition schema,
        RouterContextOwner owner,
        string rootName,
        List<Contribution> contributions,
        bool remove)
    {
        var roots = schema.Types
            .OfType<MutableInputObjectTypeDefinition>()
            .Where(static t => t.Directives.ContainsName(DirectiveNames.RouterContext))
            .ToArray();

        if (roots.Length == 0)
        {
            return;
        }

        var contextTypes = new HashSet<MutableInputObjectTypeDefinition>(roots);
        var nestedRoots = new HashSet<MutableInputObjectTypeDefinition>();
        var pending = new Queue<MutableInputObjectTypeDefinition>(roots);

        while (pending.TryDequeue(out var type))
        {
            foreach (var field in type.Fields.AsEnumerable())
            {
                if (field.Type.NamedType() is not MutableInputObjectTypeDefinition nested)
                {
                    continue;
                }

                if (nested.Directives.ContainsName(DirectiveNames.RouterContext))
                {
                    if (nestedRoots.Add(nested))
                    {
                        _log.Write(RouterContextNestedRoot(nested, field, schema));
                    }
                }
                else if (contextTypes.Add(nested))
                {
                    pending.Enqueue(nested);
                }
            }
        }

        if (remove)
        {
            var sharedTypes = FindSharedTypes(schema, contextTypes);

            foreach (var type in sharedTypes)
            {
                _log.Write(RouterContextTypeShared(type, schema));
            }

            if (sharedTypes.Count > 0)
            {
                return;
            }
        }

        if (nestedRoots.Count > 0)
        {
            return;
        }

        foreach (var type in schema.Types.OfType<MutableInputObjectTypeDefinition>())
        {
            if (!contextTypes.Contains(type))
            {
                continue;
            }

            var typeName = type.Directives.ContainsName(DirectiveNames.RouterContext) ? rootName : type.Name;

            foreach (var field in type.Fields.AsEnumerable())
            {
                if (TryGetBinding(field, owner, schema, out var binding))
                {
                    contributions.Add(new Contribution(typeName, field, binding, owner, schema));
                }
            }
        }

        if (remove)
        {
            foreach (var type in contextTypes)
            {
                schema.Types.Remove(type);
            }
        }
    }

    private static HashSet<MutableInputObjectTypeDefinition> FindSharedTypes(
        MutableSchemaDefinition schema,
        HashSet<MutableInputObjectTypeDefinition> contextTypes)
    {
        var sharedTypes = new HashSet<MutableInputObjectTypeDefinition>();

        foreach (var type in schema.Types)
        {
            switch (type)
            {
                case MutableInputObjectTypeDefinition input when !contextTypes.Contains(input):
                    CheckFields(input.Fields.AsEnumerable());
                    break;
                case MutableComplexTypeDefinition complex:
                    foreach (var field in complex.Fields.AsEnumerable())
                    {
                        CheckFields(field.Arguments.AsEnumerable());
                    }
                    break;
            }
        }

        foreach (var directive in schema.DirectiveDefinitions)
        {
            CheckFields(directive.Arguments.AsEnumerable());
        }

        return sharedTypes;

        void CheckFields(IEnumerable<MutableInputFieldDefinition> fields)
        {
            foreach (var field in fields)
            {
                if (field.Type.NamedType() is MutableInputObjectTypeDefinition input
                    && contextTypes.Contains(input))
                {
                    sharedTypes.Add(input);
                }
            }
        }
    }

    private bool TryGetBinding(
        MutableInputFieldDefinition field,
        RouterContextOwner owner,
        MutableSchemaDefinition schema,
        out RouterContextBinding? binding)
    {
        binding = null;

        var bindingDirectives = field.Directives
            .AsEnumerable()
            .Where(static d => s_bindingDirectiveNames.Contains(d.Name))
            .ToArray();

        if (bindingDirectives.Length == 0)
        {
            return true;
        }

        if (bindingDirectives.Length > 1)
        {
            _log.Write(
                RouterContextFieldMultipleBindings(
                    field,
                    bindingDirectives.Select(static d => d.Name),
                    schema));
            return false;
        }

        var directive = bindingDirectives[0];

        if (directive.Name == DirectiveNames.FromHttpContext)
        {
            binding = RouterContextBinding.FromHttpContext();
            return true;
        }

        if (directive.Name == DirectiveNames.FromEnvironmentVariable)
        {
            if (directive.Arguments.TryGetValue(WellKnownArgumentNames.Name, out var name)
                && name is StringValueNode { Value: var variableName })
            {
                binding = RouterContextBinding.FromEnvironmentVariable(variableName);
                return true;
            }

            return false;
        }

        var path = directive.Arguments.TryGetValue(WellKnownArgumentNames.Path, out var value)
            && value is StringValueNode { Value: var pathValue }
            ? pathValue
            : string.Empty;

        if (!RouterContextPath.IsValid(path))
        {
            _log.Write(RouterContextPathInvalid(path, directive, field, schema));
            return false;
        }

        binding = directive.Name == DirectiveNames.FromSettings
            ? RouterContextBinding.FromSettings(
                path,
                owner.Kind is RouterContextOwnerKind.SourceSchema ? owner.Name : null)
            : RouterContextBinding.FromRouterContext(path);
        return true;
    }

    private Dictionary<string, TypeBuilder> Merge(
        string rootName,
        List<Contribution> contributions,
        out List<Contribution> accepted)
    {
        accepted = [];
        var types = new Dictionary<string, TypeBuilder>(StringComparer.Ordinal)
        {
            { rootName, new TypeBuilder(rootName) }
        };

        foreach (var contribution in contributions)
        {
            if (!types.TryGetValue(contribution.TypeName, out var type))
            {
                type = new TypeBuilder(contribution.TypeName);
                types.Add(contribution.TypeName, type);
            }

            if (type.Fields.TryGetValue(contribution.Field.Name, out var existing))
            {
                _log.Write(
                    RouterContextFieldDeclaredTwice(
                        contribution.Field.Coordinate,
                        existing.Owner.Name,
                        contribution.Owner.Name,
                        contribution.Schema));
                continue;
            }

            accepted.Add(contribution);
            type.Fields.Add(
                contribution.Field.Name,
                new RouterContextField(
                    contribution.Field.Name,
                    contribution.TypeNode,
                    contribution.DefaultValue,
                    contribution.Binding,
                    contribution.Owner));
        }

        return types;
    }

    private void ValidateUnboundFields(List<Contribution> contributions)
    {
        foreach (var contribution in contributions)
        {
            if (contribution.Binding is null
                && contribution.Owner.Kind is not RouterContextOwnerKind.BuiltIn
                && contribution.Field.Type.NamedType() is not MutableInputObjectTypeDefinition)
            {
                _log.Write(RouterContextFieldUnbound(contribution.Field, contribution.Schema));
            }
        }
    }

    private void ValidateTypeNames(IEnumerable<string> routerContextTypeNames)
    {
        foreach (var name in routerContextTypeNames)
        {
            foreach (var schema in _sourceSchemas)
            {
                if (schema.Types.TryGetType(name, out var type))
                {
                    _log.Write(RouterContextTypeClash(type, schema));
                    break;
                }
            }
        }
    }

    private sealed record Contribution(
        string TypeName,
        MutableInputFieldDefinition Field,
        RouterContextBinding? Binding,
        RouterContextOwner Owner,
        MutableSchemaDefinition Schema)
    {
        private readonly InputValueDefinitionNode _fieldNode = Field.ToSyntaxNode();

        public ITypeNode TypeNode => _fieldNode.Type;

        public IValueNode? DefaultValue => _fieldNode.DefaultValue;
    }

    private sealed class TypeBuilder(string name)
    {
        public Dictionary<string, RouterContextField> Fields { get; } = [];

        public RouterContextType ToType() => new(name, [.. Fields.Values]);
    }
}
