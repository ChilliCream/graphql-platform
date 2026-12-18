using System.Collections.Immutable;
using HotChocolate.Execution;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Types;
using HotChocolate.Fusion.Types.Rewriters;
using HotChocolate.Language;
using HotChocolate.Types;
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
    internal static SelectionSetNode UnresolvedReadBindings { get; } = new([]);

    internal IValueNode? DefaultValue { get; init; }

    // The dependency tree retains field names, arguments and type conditions; aliases are
    // the response keys from the compiled operation. Null denotes legacy absence;
    // UnresolvedReadBindings denotes a failed binding attempt.
    internal SelectionSetNode? ReadBindings { get; init; }

    // The response keys of ReadBindings by map segment and runtime type; null when
    // ReadBindings is null.
    internal RequirementReadScope? ReadScope { get; init; }

    internal IValueSelectionNode? AuthoredContextMap { get; init; }

    internal ImmutableArray<SelectionSetNode?> ContextReadBindings { get; init; }

    // The response keys of ContextReadBindings, in the same order.
    internal ImmutableArray<RequirementReadScope?> ContextReadScopes { get; init; }

    internal OperationRequirement BindIfSupported(Operation operation, string? apolloEntityType)
    {
#if NITRO
        if (UsesExtendedSyntax(Map))
        {
            return Bind(operation);
        }
#endif
        if (apolloEntityType is not null
            && HasNestedReads(ValueSelectionToSelectionSetRewriter.Rewrite([Map]))
            && operation.Schema is FusionSchemaDefinition schema
            && schema.GetPossibleTypes(
                schema.Types.GetType(apolloEntityType, allowInaccessibleFields: true),
                includeInaccessible: true).Length > 0)
        {
            return Bind(operation);
        }

        return this;
    }

    private static bool HasNestedReads(SelectionSetNode reads)
        => reads.Selections.Any(selection => selection switch
        {
            FieldNode { SelectionSet: not null } => true,
            InlineFragmentNode fragment => HasNestedReads(fragment.SelectionSet),
            _ => false
        });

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

    private OperationRequirement Bind(Operation operation)
    {
        var reads = ValueSelectionToSelectionSetRewriter.Rewrite([Map]);
        var parents = ResolveReadParents(operation, Path);
        var contextReads = ValueSelectionToSelectionSetRewriter.RewriteContextPaths(
            [AuthoredContextMap ?? Map]);
        var schema = operation.Schema;
        var contextBindings = ImmutableArray.CreateBuilder<SelectionSetNode?>(ContextRoots.Length);
        var contextScopes =
            ImmutableArray.CreateBuilder<RequirementReadScope?>(ContextRoots.Length);
        foreach (var root in ContextRoots)
        {
            var contextParents = ResolveReadParents(operation, root.Path);
            if (!root.TypeNames.IsEmpty)
            {
                contextParents.RemoveAll(parent => !root.TypeNames.Contains(parent.Type.Name));
            }

            var contextBinding = contextReads.TryGetValue(root.Name, out var selectionSet)
                ? BindReads(selectionSet, contextParents, expectedKey: null,
                    responsePath: AuthoredContextMap is null)
                    ?? UnresolvedReadBindings
                : null;
            contextBindings.Add(contextBinding);
            contextScopes.Add(contextBinding is null
                ? null
                : RequirementReadScope.Create(Map, contextBinding, contextParents, schema));
        }

        var readBindings = BindReads(reads, parents, InternalAlias, responsePath: false)
            ?? UnresolvedReadBindings;
        return this with
        {
            ReadBindings = readBindings,
            ReadScope = RequirementReadScope.Create(Map, readBindings, parents, schema),
            ContextReadBindings = contextBindings.MoveToImmutable(),
            ContextReadScopes = contextScopes.MoveToImmutable()
        };
    }

    private SelectionSetNode? BindReads(
        SelectionSetNode reads,
        List<SelectionSet> parents,
        string? expectedKey,
        bool responsePath)
    {
        var bound = new List<ISelectionNode>(reads.Selections.Count);

        foreach (var read in reads.Selections)
        {
            if (read is InlineFragmentNode fragment)
            {
                var scoped = NarrowReadParents(parents, fragment.TypeCondition?.Name.Value);
                if (scoped.Count == 0)
                {
                    continue;
                }

                if (BindReads(fragment.SelectionSet, scoped, expectedKey, responsePath)
                    is not { } children)
                {
                    return null;
                }

                bound.Add(fragment.WithSelectionSet(children));
                continue;
            }

            if (read is not FieldNode field)
            {
                return null;
            }

            var byResponseKey = new Dictionary<string, List<Selection>>(StringComparer.Ordinal);
            foreach (var parent in parents)
            {
                var match = MatchRead(parent, field, expectedKey, responsePath);
                if (match is null)
                {
                    return null;
                }

                if (!byResponseKey.TryGetValue(match.ResponseName, out var matches))
                {
                    matches = [];
                    byResponseKey.Add(match.ResponseName, matches);
                }

                matches.Add(match);
            }

            foreach (var (responseKey, matches) in byResponseKey)
            {
                if (byResponseKey.Count == 1)
                {
                    if (!AddBoundField(responseKey, matches, out var boundField))
                    {
                        return null;
                    }

                    bound.Add(boundField);
                    continue;
                }

                foreach (var match in matches)
                {
                    if (!AddBoundField(responseKey, [match], out var boundField))
                    {
                        return null;
                    }

                    bound.Add(new InlineFragmentNode(null,
                        new NamedTypeNode(match.DeclaringSelectionSet.Type.Name),
                        [],
                        new SelectionSetNode([boundField])));
                }
            }

            if (byResponseKey.Count == 0)
            {
                return null;
            }

            bool AddBoundField(
                string responseKey, List<Selection> matches, out FieldNode boundField)
            {
                SelectionSetNode? children = null;
                if (field.SelectionSet is { } selectionSet)
                {
                    var childParents = GetReadChildren(matches);

                    // An abstract type without possible types can only yield null, so there
                    // is nothing to bind below it and its reads keep their authored form.
                    children = childParents.Count == 0 && !matches.Exists(static m => m.IsLeaf)
                        ? selectionSet
                        : BindReads(selectionSet, childParents, expectedKey: null, responsePath);
                }

                var logical = field;
                if (responsePath && matches[0].Field.Name != field.Name.Value)
                {
                    var source = matches[0].SyntaxNodes[0].Node;
                    logical = new FieldNode(source.Name, null, [], source.Arguments, null);
                }

                var alias = responseKey == logical.Name.Value
                    ? null
                    : new HotChocolate.Language.NameNode(responseKey);
                boundField = logical.WithAlias(alias).WithSelectionSet(children);
                return field.SelectionSet is null || children is not null;
            }
        }

        return new SelectionSetNode(MergeReadScopes(bound));
    }

    private static List<ISelectionNode> MergeReadScopes(List<ISelectionNode> reads)
    {
        for (var i = 0; i < reads.Count; i++)
        {
            var children = reads[i] switch
            {
                FieldNode composite => composite.SelectionSet,
                InlineFragmentNode fragment => fragment.SelectionSet,
                _ => null
            };
            if (children is null)
            {
                continue;
            }

            List<ISelectionNode>? combined = null;
            for (var j = i + 1; j < reads.Count; j++)
            {
                if (GetCompatibleReadChildren(reads[i], reads[j]) is { } otherChildren)
                {
                    combined ??= [.. children.Selections];
                    combined.AddRange(otherChildren.Selections);
                    reads.RemoveAt(j--);
                }
            }

            if (combined is not null)
            {
                var merged = new SelectionSetNode(MergeReadScopes(combined));
                reads[i] = reads[i] is FieldNode field
                    ? field.WithSelectionSet(merged)
                    : ((InlineFragmentNode)reads[i]).WithSelectionSet(merged);
            }
        }

        return reads;
    }

    private static SelectionSetNode? GetCompatibleReadChildren(
        ISelectionNode left, ISelectionNode right)
        => (left, right) switch
        {
            (FieldNode field, FieldNode other)
                when field.Name.Value == other.Name.Value
                    && field.Alias?.Value == other.Alias?.Value
                    && HaveSameArguments(field.Arguments, other.Arguments) => other.SelectionSet,
            (InlineFragmentNode fragment, InlineFragmentNode other)
                when fragment.TypeCondition?.Name.Value == other.TypeCondition?.Name.Value
                    && fragment.Directives.SequenceEqual(other.Directives, SyntaxComparer.BySyntax)
                => other.SelectionSet,
            _ => null
        };

    internal static bool HaveSameArguments(
        IReadOnlyList<HotChocolate.Language.ArgumentNode> left,
        IReadOnlyList<HotChocolate.Language.ArgumentNode> right)
        => left.Count == right.Count
            && left.All(argument => right.Contains(argument, SyntaxComparer.BySyntax));

    private static Selection? MatchRead(
        SelectionSet parent, FieldNode field, string? expectedKey, bool responsePath)
    {
        Selection? match = null;
        var rank = 0;
        var ambiguous = false;

        foreach (var candidate in parent.Selections)
        {
            if (expectedKey is not null && candidate.ResponseName != expectedKey)
            {
                continue;
            }

            if (responsePath
                && candidate.ResponseName == field.Name.Value
                && candidate.Field.Name != field.Name.Value)
            {
                return candidate;
            }

            if (candidate.Field.Name != field.Name.Value)
            {
                continue;
            }

            foreach (var syntax in candidate.SyntaxNodes)
            {
                if (!HaveSameArguments(field.Arguments, syntax.Node.Arguments))
                {
                    continue;
                }

                var candidateRank = syntax.Node.Directives.Any(
                    d => d.Name.Value == "fusion__requirement")
                    ? 3
                    : candidate.ResponseName == field.Name.Value ? 2 : 1;
                if (candidateRank > rank)
                {
                    match = candidate;
                    rank = candidateRank;
                    ambiguous = false;
                }
                else if (candidateRank == rank && candidate != match)
                {
                    ambiguous = true;
                }
            }
        }

        return ambiguous ? null : match;
    }

    private static List<SelectionSet> ResolveReadParents(Operation operation, SelectionPath path)
    {
        var parents = new List<SelectionSet> { operation.RootSelectionSet };

        for (var i = 0; i < path.Length; i++)
        {
            var segment = path[i];
            if (segment.Kind == SelectionPathSegmentKind.InlineFragment)
            {
                parents = NarrowReadParents(parents, segment.Name);
            }
            else
            {
                var matches = new List<Selection>(parents.Count);
                foreach (var parent in parents)
                {
                    if (parent.TryGetSelection(segment.Name, out var selection))
                    {
                        matches.Add(selection);
                    }
                }

                parents = GetReadChildren(matches);
            }
        }

        return parents;
    }

    internal static List<SelectionSet> GetReadChildren(IEnumerable<Selection> selections)
    {
        var children = new List<SelectionSet>();
        foreach (var selection in selections)
        {
            if (selection.IsLeaf)
            {
                continue;
            }

            var operation = selection.DeclaringSelectionSet.DeclaringOperation;
            var schema = (FusionSchemaDefinition)operation.Schema;
            foreach (var type in schema.GetPossibleTypes(
                selection.Field.Type.NamedType(), includeInaccessible: true))
            {
                children.Add(operation.GetSelectionSet(selection, type));
            }
        }

        return children;
    }

    private static List<SelectionSet> NarrowReadParents(
        List<SelectionSet> parents, string? typeName)
    {
        if (typeName is null)
        {
            return parents;
        }

        return parents.FindAll(parent => parent.Type.Name == typeName
            || ((FusionSchemaDefinition)parent.DeclaringOperation.Schema).Types.TryGetType(
                typeName, allowInaccessibleFields: true, out var type)
                && type.IsAssignableFrom(parent.Type));
    }
}
