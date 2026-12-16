using HotChocolate.Fusion.Options;
using HotChocolate.Types;
using static HotChocolate.Fusion.Properties.CompositionResources;

namespace HotChocolate.Fusion;

internal static class ThrowHelper
{
    public static InvalidOperationException ReservedBatchEntryName(string name)
        => new($"'{name}' cannot be used as an entry name in a batch settings file.");

    public static InvalidOperationException DuplicateSettingsEntry(string name)
        => new($"The settings entry '{name}' is defined more than once.");

    public static InvalidOperationException BatchEntryMustBeObject(string name)
        => new($"The settings entry '{name}' must be an object.");

    public static InvalidOperationException UnexpectedCaseBudgetExceededBehavior(
        CaseBudgetExceededBehavior behavior)
        => new($"The case budget exceeded behavior '{behavior}' is invalid.");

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
}
