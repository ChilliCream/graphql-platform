using System.Collections.Immutable;
using HotChocolate.Fusion.Errors;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Logging.Contracts;
using HotChocolate.Fusion.Results;
using HotChocolate.Language;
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

        Collect(builtIn, RouterContextOwner.BuiltIn, contributions, remove: false);

        if (!string.IsNullOrWhiteSpace(_gatewaySourceText))
        {
            var gateway = ParseDefinitions("gateway", _gatewaySourceText);

            if (gateway is null)
            {
                return ErrorHelper.RouterContextCompositionFailed();
            }

            Collect(gateway, RouterContextOwner.Gateway, contributions, remove: false);
        }

        foreach (var schema in _sourceSchemas)
        {
            Collect(schema, RouterContextOwner.SourceSchema(schema.Name), contributions, remove: true);
        }

        var types = Merge(contributions, out var accepted);
        ValidateUnboundFields(accepted, types);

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
        List<Contribution> contributions,
        bool remove)
    {
        var routerContextTypes = schema.Types
            .OfType<MutableInputObjectTypeDefinition>()
            .Where(static t => IsRouterContextType(t))
            .ToArray();

        foreach (var type in routerContextTypes)
        {
            foreach (var field in type.Fields.AsEnumerable())
            {
                if (TryGetBinding(field, owner, schema, out var binding))
                {
                    contributions.Add(new Contribution(type.Name, field, binding, owner, schema));
                }
            }

            if (remove)
            {
                schema.Types.Remove(type);
            }
        }
    }

    private static bool IsRouterContextType(MutableInputObjectTypeDefinition type)
        => type.Name == WellKnownTypeNames.RouterContext
            || type.Directives.ContainsName(DirectiveNames.RouterContext);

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
        List<Contribution> contributions,
        out List<Contribution> accepted)
    {
        accepted = [];
        var types = new Dictionary<string, TypeBuilder>(StringComparer.Ordinal);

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

    private void ValidateUnboundFields(
        List<Contribution> contributions,
        Dictionary<string, TypeBuilder> types)
    {
        foreach (var contribution in contributions)
        {
            if (contribution.Binding is null
                && contribution.Owner.Kind is not RouterContextOwnerKind.BuiltIn
                && !types.ContainsKey(contribution.TypeNode.NamedType().Name.Value))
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
        public Dictionary<string, RouterContextField> Fields { get; } = new(StringComparer.Ordinal);

        public RouterContextType ToType() => new(name, [.. Fields.Values]);
    }
}
