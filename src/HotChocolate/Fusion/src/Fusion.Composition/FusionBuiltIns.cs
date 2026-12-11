using System.Collections.Frozen;
using HotChocolate.Fusion.Definitions;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.WellKnownTypeNames;

namespace HotChocolate.Fusion;

internal static class FusionBuiltIns
{
    private static readonly MutableScalarTypeDefinition s_fieldSelectionMapType =
        MutableScalarTypeDefinition.Create(FieldSelectionMap);

    private static readonly MutableScalarTypeDefinition s_fieldSelectionSetType =
        MutableScalarTypeDefinition.Create(FieldSelectionSet);

    private static readonly MutableScalarTypeDefinition s_stringType = BuiltIns.String.Create();

    private static readonly MutableScalarTypeDefinition s_intType = BuiltIns.Int.Create();

    // The three connector types and the definitions of @http and @httpSource that bind to them are
    // templates for name lookups. They are never added to a schema; ConnectorTypeInjection creates
    // per-schema instances.
    private static readonly MutableEnumTypeDefinition s_httpMethodType =
        new HttpMethodMutableEnumTypeDefinition();

    private static readonly MutableInputObjectTypeDefinition s_httpHeaderInputType =
        new HttpHeaderInputMutableInputObjectTypeDefinition(s_stringType);

    private static readonly MutableInputObjectTypeDefinition s_connectorErrorsInputType =
        new ConnectorErrorsInputMutableInputObjectTypeDefinition(s_stringType);

    public static FrozenDictionary<string, MutableDirectiveDefinition> SourceSchemaDirectives { get; } =
        new HashSet<MutableDirectiveDefinition>(
        [
            new AuthenticatedMutableDirectiveDefinition(),
            new BatchMutableDirectiveDefinition(s_intType),
            new ContextMutableDirectiveDefinition(s_stringType),
            new EventCursorMutableDirectiveDefinition(),
            new ExternalMutableDirectiveDefinition(),
            new FromEnvironmentVariableMutableDirectiveDefinition(s_stringType),
            new FromHttpContextMutableDirectiveDefinition(),
            new FromRouterContextMutableDirectiveDefinition(s_stringType),
            new FromSettingsMutableDirectiveDefinition(s_stringType),
            new HttpMutableDirectiveDefinition(
                s_stringType,
                s_httpMethodType,
                s_httpHeaderInputType,
                s_connectorErrorsInputType),
            new HttpSourceMutableDirectiveDefinition(
                s_stringType,
                s_httpHeaderInputType,
                s_connectorErrorsInputType),
            new ImplementMutableDirectiveDefinition(),
            new InaccessibleMutableDirectiveDefinition(),
            new InterfaceObjectMutableDirectiveDefinition(),
            new InternalMutableDirectiveDefinition(),
            new IsMutableDirectiveDefinition(s_fieldSelectionMapType),
            new KeyMutableDirectiveDefinition(s_fieldSelectionSetType),
            new LookupMutableDirectiveDefinition(),
            new MapMutableDirectiveDefinition(s_stringType),
            new OverrideMutableDirectiveDefinition(s_stringType),
            new PolicyMutableDirectiveDefinition(s_stringType),
            new ProvidesMutableDirectiveDefinition(s_fieldSelectionSetType),
            new RequireMutableDirectiveDefinition(s_fieldSelectionMapType),
            new RequiresScopesMutableDirectiveDefinition(s_stringType),
            new RouterContextMutableDirectiveDefinition(),
            new ShareableMutableDirectiveDefinition(),
            new EventStreamMutableDirectiveDefinition(s_fieldSelectionSetType, s_stringType)
        ]).ToFrozenDictionary(d => d.Name);

    public static FrozenDictionary<string, MutableScalarTypeDefinition> SourceSchemaScalars { get; } =
        new HashSet<MutableScalarTypeDefinition>([s_fieldSelectionMapType, s_fieldSelectionSetType])
            .ToFrozenDictionary(s => s.Name);

    public static bool IsBuiltInConnectorType(ITypeDefinition type)
    {
        return type is HttpMethodMutableEnumTypeDefinition
            or HttpHeaderInputMutableInputObjectTypeDefinition
            or ConnectorErrorsInputMutableInputObjectTypeDefinition;
    }

    public static bool IsBuiltInSourceSchemaScalar(string typeName)
    {
        return typeName switch
        {
            FieldSelectionMap or FieldSelectionSet => true,
            _ => false
        };
    }
}
