using HotChocolate.Fusion.ApolloConnect.Mapping;
using HotChocolate.Fusion.Options;
using HotChocolate.Fusion.RouterContext;
using HotChocolate.Types;
using static HotChocolate.Fusion.Properties.CompositionResources;

namespace HotChocolate.Fusion;

internal static class ThrowHelper
{
    public static ApolloMappingSyntaxException ApolloInvalidArgumentKey(ApolloKeyNode key)
        => CreateApolloMappingSyntaxException(
            key.Location,
            string.Format(ThrowHelper_ApolloInvalidArgumentKey, key.Name));

    public static ApolloMappingSyntaxException ApolloUnresolvedBatchGet(
        ApolloMappingLocation location)
        => CreateApolloMappingSyntaxException(location, ThrowHelper_ApolloUnresolvedBatchGet);

    public static ApolloMappingSyntaxException ApolloBaseUrlDisallowedVariable(
        ApolloMappingReader reader,
        int position,
        string sourceName)
    {
        var (line, column) = reader.GetLineAndColumn(position);
        return new ApolloMappingSyntaxException(
            string.Format(ThrowHelper_ApolloBaseUrlDisallowedVariable, sourceName),
            position,
            line,
            column);
    }

    public static ApolloMappingSyntaxException ApolloUnknownMethod(ApolloMethodStepNode method)
        => CreateApolloMappingSyntaxException(
            method.Location,
            string.Format(ThrowHelper_ApolloUnknownMethod, method.Name));

    public static ApolloMappingSyntaxException ApolloExpressionNotSupported(
        ApolloMappingLocation location,
        string text)
        => CreateApolloMappingSyntaxException(
            location,
            string.Format(ThrowHelper_ApolloExpressionNotSupported, text));

    public static ApolloMappingSyntaxException ApolloObjectMemberNotSupported(
        ApolloMappingLocation location,
        string text)
        => CreateApolloMappingSyntaxException(
            location,
            string.Format(ThrowHelper_ApolloObjectMemberNotSupported, text));

    public static ApolloMappingSyntaxException ApolloPathHeadNotSupported(
        ApolloMappingLocation location,
        string text)
        => CreateApolloMappingSyntaxException(
            location,
            string.Format(ThrowHelper_ApolloPathHeadNotSupported, text));

    public static ApolloMappingSyntaxException ApolloQuotedOutputKeyNotSupported(
        ApolloMappingLocation location)
        => CreateApolloMappingSyntaxException(
            location,
            ThrowHelper_ApolloQuotedOutputKeyNotSupported);

    public static ApolloMappingSyntaxException ApolloAsBindingNotSupported(
        ApolloMappingLocation location)
        => CreateApolloMappingSyntaxException(location, ThrowHelper_ApolloAsBindingNotSupported);

    public static InvalidOperationException ReservedBatchEntryName(string name)
        => new($"'{name}' cannot be used as an entry name in a batch settings file.");

    public static InvalidOperationException DuplicateSettingsEntry(string name)
        => new($"The settings entry '{name}' is defined more than once.");

    public static InvalidOperationException BatchEntryMustBeObject(string name)
        => new($"The settings entry '{name}' must be an object.");

    public static InvalidOperationException SchemaLevelOptionInBatchEntry(string name, string entry)
        => new($"'{name}' is a schema-level option and cannot be set in the settings entry '{entry}'.");

    public static InvalidOperationException UnexpectedCaseBudgetExceededBehavior(
        CaseBudgetExceededBehavior behavior)
        => new($"The case budget exceeded behavior '{behavior}' is invalid.");

    public static InvalidOperationException UnexpectedRouterContextBindingKind(
        RouterContextBindingKind kind)
        => new($"The router context binding kind '{kind}' is invalid.");

    public static ArgumentOutOfRangeException UnexpectedCostCoordinateKind(CostCoordinateKind kind)
        => new(nameof(kind));

    public static InvalidOperationException PolicyDirectiveArgumentInvalid(
        string directiveName,
        string argumentName)
        => new(string.Format(PolicyDirective_Argument_Invalid, directiveName, argumentName));

    public static InvalidOperationException UnexpectedTypeKind(TypeKind kind)
        => new(string.Format(PolicyInheritance_UnexpectedTypeKind, kind));

    public static InvalidOperationException UnknownSourceSchema(string schemaName)
        => new($"The source schema '{schemaName}' has no index in the schema set table.");

    public static ArgumentOutOfRangeException InvalidDefaultListSize(int value)
        => new(
            nameof(SourceSchemaMergerOptions.DefaultListSize),
            value,
            "The value must be non-negative.");

    public static ArgumentOutOfRangeException InvalidMaxFieldCost(double value)
        => new(
            nameof(SourceSchemaMergerOptions.MaxFieldCost),
            value,
            "The value must be a non-negative finite number.");

    public static ArgumentOutOfRangeException InvalidMaxTypeCost(double value)
        => new(
            nameof(SourceSchemaMergerOptions.MaxTypeCost),
            value,
            "The value must be a non-negative finite number.");

    public static ArgumentOutOfRangeException InvalidMaxResponseSize(double value)
        => new(
            nameof(SourceSchemaMergerOptions.MaxResponseSize),
            value,
            "The value must be a non-negative finite number.");

    public static ArgumentOutOfRangeException InvalidCostPlanCacheSize(int value)
        => new(
            nameof(SourceSchemaMergerOptions.CostPlanCacheSize),
            value,
            "The value must be positive.");

    private static ApolloMappingSyntaxException CreateApolloMappingSyntaxException(
        ApolloMappingLocation location,
        string message)
        => new(message, location.Start, location.Line, location.Column);
}
