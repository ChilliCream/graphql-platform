using System.Collections.Immutable;
using HotChocolate.Execution;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Language.Visitors;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Planning;

public sealed partial class OperationPlanner
{
    private ImmutableList<PlanStep> SelectKeysOfListsReadTwice(ImmutableList<PlanStep> planSteps)
    {
        if (!HasTwoStepsOfOneSchema(planSteps))
        {
            return planSteps;
        }

        var reads = new List<ListRead>();
        foreach (var planStep in planSteps)
        {
            if (planStep is not OperationPlanStep { SchemaName: not null, ConditionAlternatives.Length: 0 } step
                || GetLookupResult(step) is not { } selectionSet)
            {
                continue;
            }

            var path = ImmutableArray.CreateBuilder<PathField>();
            ImmutableArray<FusionObjectTypeDefinition> scope = default;
            for (var i = 0; i < step.Target.Length; i++)
            {
                var segment = step.Target[i];
                if (segment.Kind is SelectionPathSegmentKind.Field)
                {
                    path.Add(new(segment.Name, scope));
                    scope = default;
                }
                else if (_schema.Types.TryGetType(segment.Name, allowInaccessibleFields: true, out var type))
                {
                    scope = NarrowScope(scope, type);
                }
            }

            var conditions = step.Conditions.Select(t => new DirectiveNode(
                t.PassingValue ? "include" : "skip", new ArgumentNode("if", new VariableNode(t.VariableName))));
            CollectListReads(step, selectionSet, step.Type, path.ToImmutable(), scope, [.. conditions], reads);
        }

        Dictionary<SelectionSetNode, List<ISelectionNode>> additions = [with(ReferenceEqualityComparer.Instance)];
        foreach (var provider in reads)
        {
            foreach (var reader in reads)
            {
                if (provider.Step.Id != reader.Step.Id
                    && provider.Step.SchemaName == reader.Step.SchemaName
                    && provider.ItemType == reader.ItemType
                    && provider.Field.Name.Value == reader.Field.Name.Value
                    && provider.Path.Length == reader.Path.Length
                    && provider.Path.Zip(reader.Path).All(t => Overlaps(t.First, t.Second))
                    && provider.Field.Arguments.Count == reader.Field.Arguments.Count
                    && provider.Field.Arguments.All(t => reader.Field.Arguments.Contains(t, SyntaxComparer.BySyntax)))
                {
                    AddKey(provider, reader.Field.SelectionSet!, additions);
                }
            }
        }

        return additions.Count == 0
            ? planSteps
            : [.. planSteps.Select(t => t is OperationPlanStep step
                && s_listKeyRewriter.Rewrite(step.Definition, additions) is OperationDefinitionNode rewritten
                && !ReferenceEquals(rewritten, step.Definition)
                    ? step with { Definition = rewritten }
                    : t)];
    }

    private static bool HasTwoStepsOfOneSchema(ImmutableList<PlanStep> planSteps)
    {
        for (var i = 0; i < planSteps.Count; i++)
        {
            for (var j = i + 1; j < planSteps.Count; j++)
            {
                if (planSteps[i] is OperationPlanStep { SchemaName: { } schemaName }
                    && planSteps[j] is OperationPlanStep { SchemaName: { } other }
                    && schemaName == other)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static SelectionSetNode? GetLookupResult(OperationPlanStep step)
    {
        var set = step.Definition.SelectionSet;
        if (step.Lookup is { } lookup)
        {
            foreach (var fieldName in lookup.Path.Append(lookup.FieldName))
            {
                if (!TryFindFieldWithSelectionSet(set, fieldName, out var field))
                {
                    return null;
                }
                set = field.SelectionSet!;
            }
        }
        return set;
    }

    private void CollectListReads(
        OperationPlanStep step, SelectionSetNode set, ITypeDefinition type, ImmutableArray<PathField> path,
        ImmutableArray<FusionObjectTypeDefinition> scope, ImmutableArray<DirectiveNode> conditions,
        List<ListRead> reads)
    {
        if (!scope.IsDefault && scope.IsEmpty)
        {
            return;
        }

        foreach (var selection in set.Selections)
        {
            var here = conditions.AddRange(GetConditions(selection.Directives));
            if (selection is InlineFragmentNode fragment)
            {
                if (fragment.TypeCondition is { } condition
                    && _schema.Types.TryGetType(condition.Name.Value, allowInaccessibleFields: true, out var next))
                {
                    CollectListReads(step, fragment.SelectionSet, next, path, NarrowScope(scope, next), here, reads);
                }
                else
                {
                    CollectListReads(step, fragment.SelectionSet, type, path, scope, here, reads);
                }
            }
            else if (selection is FieldNode { SelectionSet: { } child } field
                && type is FusionComplexTypeDefinition complex
                && complex.Fields.TryGetField(field.Name.Value, allowInaccessibleFields: true, out var definition)
                && definition.Type.NamedType() is FusionComplexTypeDefinition or FusionUnionTypeDefinition)
            {
                var childType = definition.Type.NamedType();
                var childPath = path.Add(new(ResponseName(field), scope));
                if (definition.Type.IsListType() && childType is FusionComplexTypeDefinition itemType)
                {
                    reads.Add(new(step, childPath, field, itemType, here));
                }
                CollectListReads(step, child, childType, childPath, default, here, reads);
            }
        }
    }

    private ImmutableArray<FusionObjectTypeDefinition> NarrowScope(
        ImmutableArray<FusionObjectTypeDefinition> scope, ITypeDefinition type)
    {
        var possible = _schema.GetPossibleTypes(type, includeInaccessible: true);
        return scope.IsDefault ? possible : [.. scope.Intersect(possible)];
    }

    private static bool Overlaps(PathField provider, PathField reader)
        => provider.Name == reader.Name
            && (provider.Scope.IsDefault || reader.Scope.IsDefault || provider.Scope.Any(reader.Scope.Contains));

    private void AddKey(
        ListRead provider,
        SelectionSetNode reader,
        Dictionary<SelectionSetNode, List<ISelectionNode>> additions)
    {
        var existing = ReadKeyFields(reader).ToArray();
        var available = ReadKeyFields(provider.Field.SelectionSet!).ToArray();
        foreach (var lookup in _schema.GetPossibleLookups(provider.ItemType))
        {
            if (lookup.Requirements.Selections is not { Count: > 0 } requirements
                || !requirements.All(t => t is FieldNode { SelectionSet: null, Alias: null } key
                    && available.Any(o => o.Field.Name.Value == key.Name.Value))
                || !CanSelect(
                    provider.Step.SchemaName!, provider.ItemType, lookup.Requirements, allowRequirements: false))
            {
                continue;
            }

            var keys = requirements.Cast<FieldNode>().Select(key => SelectKeyOccurrence(key, available)).ToArray();
            var taken = additions.TryGetValue(reader, out var added)
                ? existing.Concat(ReadKeyFields(new SelectionSetNode(added)))
                : existing;
            if (keys.Any(k => taken.Any(t => t.Field.Name.Value != k.Field.Name.Value
                && ResponseName(t.Field) == ResponseName(k.Field))))
            {
                return;
            }

            foreach (var (field, node) in keys)
            {
                if (existing.Any(t => t.Field.Name.Value == field.Name.Value
                    && t.Node is FieldNode { Directives.Count: 0 }))
                {
                    continue;
                }
                var selection = node is FieldNode
                    ? WrapInConditions(new FieldNode(field.Name.Value).WithAlias(field.Alias),
                        provider.Conditions.AddRange(GetConditions(field.Directives)))
                    : WrapInConditions(node, provider.Conditions);
                if (added is null)
                {
                    additions.Add(reader, added = []);
                }
                if (!added.Contains(selection, SyntaxComparer.BySyntax)
                    && !reader.Selections.Contains(selection, SyntaxComparer.BySyntax))
                {
                    added.Add(selection);
                }
            }
            return;
        }
    }

    private static (FieldNode Field, ISelectionNode Node) SelectKeyOccurrence(
        FieldNode key, (FieldNode Field, ISelectionNode Node)[] available)
        => available.Where(t => t.Field.Name.Value == key.Name.Value)
            .OrderBy(t => t.Node is FieldNode field ? field.Directives.Count : int.MaxValue)
            .First();

    private static IEnumerable<(FieldNode Field, ISelectionNode Node)> ReadKeyFields(SelectionSetNode set)
        => set.Selections.SelectMany<ISelectionNode, (FieldNode, ISelectionNode)>(t => t switch
        {
            FieldNode field => [(field, field)],
            InlineFragmentNode fragment => ReadKeyFields(fragment.SelectionSet).Select(k =>
                (k.Field, (ISelectionNode)fragment.WithSelectionSet(new SelectionSetNode([k.Node])))),
            _ => []
        });

    private static string ResponseName(FieldNode field) => field.Alias?.Value ?? field.Name.Value;

    private static IEnumerable<DirectiveNode> GetConditions(IReadOnlyList<DirectiveNode> directives)
        => directives.Where(t => t.Name.Value is "include" or "skip");

    private static ISelectionNode WrapInConditions(ISelectionNode node, ImmutableArray<DirectiveNode> conditions)
    {
        foreach (var condition in conditions.Distinct<DirectiveNode>(SyntaxComparer.BySyntax))
        {
            node = node is FieldNode { Directives.Count: 0 } field
                ? field.WithDirectives([condition])
                : new InlineFragmentNode(null, null, [condition], new SelectionSetNode([node]));
        }
        return node;
    }

    private static readonly ListKeyRewriter s_listKeyRewriter = new();

    private sealed class ListKeyRewriter : SyntaxRewriter<Dictionary<SelectionSetNode, List<ISelectionNode>>>
    {
        protected override SelectionSetNode? RewriteSelectionSet(
            SelectionSetNode node, Dictionary<SelectionSetNode, List<ISelectionNode>> context)
        {
            var rewritten = base.RewriteSelectionSet(node, context)!;
            return context.TryGetValue(node, out var keys)
                ? new SelectionSetNode([.. rewritten.Selections, .. keys])
                : rewritten;
        }
    }

    private sealed record ListRead(OperationPlanStep Step, ImmutableArray<PathField> Path, FieldNode Field,
        FusionComplexTypeDefinition ItemType, ImmutableArray<DirectiveNode> Conditions);

    private readonly record struct PathField(string Name, ImmutableArray<FusionObjectTypeDefinition> Scope);
}
