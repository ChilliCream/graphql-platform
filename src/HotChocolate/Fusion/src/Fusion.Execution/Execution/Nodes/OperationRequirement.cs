using System.Collections.Immutable;
using HotChocolate.Execution;
using HotChocolate.Fusion.Language;
using HotChocolate.Language;
using IValueNode = HotChocolate.Language.IValueNode;

namespace HotChocolate.Fusion.Execution.Nodes;

/// <summary>
/// Represents a data requirement that must be supplied as a variable to an
/// operation before it can be executed.
/// </summary>
/// <param name="Key">
/// The requirement key that names the variable carrying the requirement value.
/// </param>
/// <param name="Type">
/// The declared variable type in its syntax form. It is used to emit the variable
/// declaration in the subquery, to serialize the plan, and to check whether
/// projected values satisfy the declared nullability.
/// </param>
/// <param name="Path">
/// The selection path the requirement is anchored at.
/// </param>
/// <param name="Map">
/// The field selection map that projects the requirement value from the data.
/// </param>
/// <param name="ContextRoots">
/// The roots of the context paths the requirement reads from. Entries with the same
/// name are ordered nearest first. Empty when the requirement reads no context.
/// </param>
/// <param name="InternalAlias">
/// The internal alias assigned when this requirement's field collides with a sibling
/// selection of the same response name but different arguments; the field is fetched
/// and read under this alias to keep its result separate. Null when the requirement
/// is not aliased.
/// </param>
public record OperationRequirement(
    string Key,
    ITypeNode Type,
    SelectionPath Path,
    IValueSelectionNode Map,
    ImmutableArray<RequirementContextRoot> ContextRoots,
    string? InternalAlias = null)
{
    internal IValueNode? DefaultValue { get; init; }

    /// <summary>
    /// Determines whether a field selection map uses syntax that only the Nitro Router can
    /// evaluate: function calls, lambdas, coalesce operators, literals, and context paths.
    /// </summary>
    internal static bool UsesExtendedSyntax(IFieldSelectionMapSyntaxNode node)
        => node.Kind is FieldSelectionMapSyntaxKind.FunctionCall
                or FieldSelectionMapSyntaxKind.Lambda
                or FieldSelectionMapSyntaxKind.CoalesceValueSelection
                or FieldSelectionMapSyntaxKind.LiteralValueSelection
            || node is PathNode { ContextName.Value: "context" }
            || node.GetNodes().Any(UsesExtendedSyntax);
}
