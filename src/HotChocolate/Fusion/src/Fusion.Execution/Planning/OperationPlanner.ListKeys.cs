using System.Collections.Immutable;
using HotChocolate.Execution;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Planning;

public sealed partial class OperationPlanner
{
    /// <summary>
    /// Adds the key of the items to every step that reads a list which another step of the same
    /// source schema reads with that key, under the conditions the other step has on the way to the key.
    /// </summary>
    private ImmutableList<PlanStep> SelectKeysOfListsReadTwice(ImmutableList<PlanStep> planSteps)
    {
        if (!HasTwoStepsOfOneSchema(planSteps))
        {
            return planSteps;
        }

        var reads = new List<ListRead>();

        foreach (var planStep in planSteps)
        {
            if (planStep is OperationPlanStep { SchemaName: not null, ConditionAlternatives.Length: 0 } step
                && step.Type is FusionComplexTypeDefinition type
                && FindFetchedSelectionSet(step, step.Target) is { } selectionSet)
            {
                var conditions = step.Conditions.Select(t => new DirectiveNode(
                    t.PassingValue ? "include" : "skip", new ArgumentNode("if", new VariableNode(t.VariableName))));
                var path = string.Concat(Enumerable.Range(0, step.Target.Length)
                    .Where(i => step.Target[i].Kind is SelectionPathSegmentKind.Field)
                    .Select(i => "/" + step.Target[i].Name));
                CollectListReads(step, selectionSet, type, path, [.. conditions], reads);
            }
        }

        Dictionary<FieldNode, List<ISelectionNode>>? additions = null;

        foreach (var provider in reads)
        {
            foreach (var reader in reads)
            {
                if (provider.StepId != reader.StepId
                    && provider.SchemaName == reader.SchemaName
                    && provider.Path == reader.Path
                    && provider.ItemType.Name == reader.ItemType.Name)
                {
                    AddKey(provider, reader, ref additions);
                }
            }
        }

        return additions is null
            ? planSteps
            : [.. planSteps.Select(t => t is OperationPlanStep step
                && AppendKeys(step.Definition.SelectionSet, additions) is var rewritten
                && !ReferenceEquals(rewritten, step.Definition.SelectionSet)
                    ? step with { Definition = step.Definition.WithSelectionSet(rewritten) }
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

    private void CollectListReads(
        OperationPlanStep step, SelectionSetNode selectionSet, FusionComplexTypeDefinition type,
        string path, ImmutableArray<DirectiveNode> conditions, List<ListRead> reads)
    {
        foreach (var selection in selectionSet.Selections)
        {
            var here = conditions.AddRange(GetConditions(selection.Directives));

            if (selection is InlineFragmentNode fragment)
            {
                var fragmentType = fragment.TypeCondition is { } typeCondition
                    && _schema.Types.TryGetType(typeCondition.Name.Value, out var conditionType)
                    && conditionType is FusionComplexTypeDefinition complexType
                        ? complexType
                        : type;
                CollectListReads(step, fragment.SelectionSet, fragmentType, path, here, reads);
            }
            else if (selection is FieldNode { SelectionSet: { } child } field
                && type.Fields.TryGetField(field.Name.Value, allowInaccessibleFields: true, out var definition)
                && definition.Type.NamedType() is FusionComplexTypeDefinition childType)
            {
                var childPath = path + "/" + (field.Alias?.Value ?? field.Name.Value);

                if (definition.Type.IsListType())
                {
                    var key = childPath + "|" + field.Name.Value + "(" + string.Join(",", field.Arguments) + ")";
                    reads.Add(new ListRead(step.Id, step.SchemaName!, key, field, childType, here));
                }

                CollectListReads(step, child, childType, childPath, here, reads);
            }
        }
    }

    private void AddKey(ListRead provider, ListRead reader, ref Dictionary<FieldNode, List<ISelectionNode>>? additions)
    {
        var existing = reader.Field.SelectionSet!.Selections.OfType<FieldNode>().ToArray();

        // Nothing is added when another field already has the response name of a key field.
        if (GetReadKey(provider) is not { } keyFields
            || keyFields.Any(k => HasAliasCollision(reader.Field.SelectionSet!, k)))
        {
            return;
        }

        foreach (var keyField in keyFields)
        {
            var name = keyField.Name.Value;
            var node = WrapInConditions(
                new FieldNode(name).WithAlias(keyField.Alias),
                provider.Conditions.AddRange(GetConditions(keyField.Directives)));
            additions ??= [with(ReferenceEqualityComparer.Instance)];
            var added = additions.TryGetValue(reader.Field, out var list) ? list : additions[reader.Field] = [];

            if (!existing.Any(f => f.Directives.Count == 0 && f.Name.Value == name)
                && !reader.Field.SelectionSet.Selections.Contains(node, SyntaxComparer.BySyntax)
                && !added.Contains(node, SyntaxComparer.BySyntax))
            {
                added.Add(node);
            }
        }
    }

    private static bool HasAliasCollision(SelectionSetNode set, FieldNode key)
        => set.Selections.Any(t => t is InlineFragmentNode fragment
            ? HasAliasCollision(fragment.SelectionSet, key)
            : t is FieldNode field && field.Name.Value != key.Name.Value
                && (field.Alias?.Value ?? field.Name.Value) == (key.Alias?.Value ?? key.Name.Value));

    private FieldNode[]? GetReadKey(ListRead read)
    {
        foreach (var lookup in _schema.GetPossibleLookups(read.ItemType))
        {
            var fields = lookup.Requirements.Selections
                .Select(r => r is FieldNode { SelectionSet: null, Alias: null } key
                    ? read.Field.SelectionSet!.Selections.OfType<FieldNode>()
                        .Where(t => t.Name.Value == key.Name.Value)
                        .OrderBy(t => t.Directives.Count)
                        .FirstOrDefault()
                    : null)
                .ToArray();

            if (fields.Length > 0
                && Array.TrueForAll(fields, t => t is not null)
                && CanSelect(read.SchemaName, read.ItemType, lookup.Requirements, allowRequirements: false))
            {
                return fields!;
            }
        }

        return null;
    }

    private static IEnumerable<DirectiveNode> GetConditions(IReadOnlyList<DirectiveNode> directives)
        => directives.Where(t => t.Name.Value is "include" or "skip");

    private static ISelectionNode WrapInConditions(FieldNode field, IEnumerable<DirectiveNode> conditions)
    {
        ISelectionNode node = field;
        var applied = new List<DirectiveNode>();

        foreach (var condition in conditions.Where(t => !applied.Contains(t, SyntaxComparer.BySyntax)))
        {
            node = applied.Count == 0
                ? ((FieldNode)node).WithDirectives([condition])
                : new InlineFragmentNode(null, null, [condition], new SelectionSetNode([node]));
            applied.Add(condition);
        }

        return node;
    }

    private static SelectionSetNode AppendKeys(
        SelectionSetNode selectionSet,
        Dictionary<FieldNode, List<ISelectionNode>> additions)
    {
        List<ISelectionNode>? selections = null;

        for (var i = 0; i < selectionSet.Selections.Count; i++)
        {
            var selection = selectionSet.Selections[i];
            var rewritten = selection;

            if (selection is FieldNode { SelectionSet: { } child } field)
            {
                var inner = AppendKeys(child, additions);

                if (additions.TryGetValue(field, out var keys) && keys.Count > 0)
                {
                    inner = new SelectionSetNode([.. inner.Selections, .. keys]);
                }

                rewritten = ReferenceEquals(inner, child) ? field : field.WithSelectionSet(inner);
            }
            else if (selection is InlineFragmentNode fragment
                && AppendKeys(fragment.SelectionSet, additions) is var innerFragment
                && !ReferenceEquals(innerFragment, fragment.SelectionSet))
            {
                rewritten = fragment.WithSelectionSet(innerFragment);
            }

            if (!ReferenceEquals(rewritten, selection))
            {
                selections ??= [.. selectionSet.Selections];
                selections[i] = rewritten;
            }
        }

        return selections is null ? selectionSet : new SelectionSetNode(selections);
    }

    private sealed record ListRead(
        int StepId, string SchemaName, string Path, FieldNode Field,
        FusionComplexTypeDefinition ItemType, ImmutableArray<DirectiveNode> Conditions);
}
