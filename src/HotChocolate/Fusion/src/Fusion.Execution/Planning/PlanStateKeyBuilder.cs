using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using HotChocolate.Execution;
using HotChocolate.Fusion.Types;
using HotChocolate.Fusion.Types.Metadata;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Planning;

/// <summary>
/// Keys a root fetch followed by independent direct lookups for leaf fields at one entity path.
/// Other states have no key.
/// </summary>
internal sealed class PlanStateKeyBuilder(FusionSchemaDefinition schema)
{
    private readonly StringBuilder _key = new();
    private readonly List<(OperationPlanStep Step, FieldNode Field)> _lookups = [];
    private readonly HashSet<string> _schemas = new(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<ISyntaxNode, string> _texts = new();
    private readonly Dictionary<Lookup, int> _lookupIds = new(ReferenceEqualityComparer.Instance);

    public string? Create(PlanNode node)
    {
        if (node.DeferAnchorPath is not null
            || node.EventStreamDirective is not null
            || !node.RequirementAliases.IsEmpty
            || node.OperationDefinition is not { Operation: OperationType.Query, Directives.Count: 0 }
            || node.SelectionSetIndex is not SelectionSetIndex { HasBranchScopes: false } index
            || node.Steps.Count == 0
            || node.Steps[0] is not OperationPlanStep { Lookup: null, Requirements.IsEmpty: true } root
            || !IsSupported(root)
            || !root.Target.IsRoot
            || !root.Source.IsRoot
            || root.Definition.SelectionSet.Selections is not [FieldNode { SelectionSet: { } rootEntity } rootField]
            || node.InternalOperationDefinition.SelectionSet.Selections is not
                [FieldNode { SelectionSet: { } internalEntity } internalField]
            || rootField.Directives.Count != 0
            || internalField.Directives.Count != 0
            || !IsLeafSet(rootEntity)
            || !IsLeafSet(internalEntity)
            || !schema.QueryType.Fields.TryGetField(rootField.Name.Value, out var rootDefinition)
            || rootDefinition.Type.NamedType() is not FusionObjectTypeDefinition entityType
            || rootDefinition.Sources.Members.Any(static source => source.Provides is not null
                || source.Requirements is not null || source.SourceTypeName is not null))
        {
            return null;
        }

        var path = SelectionPath.Root.AppendField(rootField.Alias?.Value ?? rootField.Name.Value);
        var entityId = index.GetId(rootEntity);
        if (!root.SelectionSets.Contains(entityId)
            || index.GetId(internalEntity) != entityId
            || !TryGetWorkItem(node.Backlog, out var work)
            || (work is not null && (!work.SelectionSet.Path.Equals(path)
                || work.SelectionSet.Type != entityType
                || work.SelectionSet.Id != entityId
                || !IsLeafSet(work.SelectionSet.Node)
                || work.KeyProviderStepId != root.Id
                || !IsDirectLookup(work.Lookup!, root, rootEntity, entityType))))
        {
            return null;
        }

        // A pending lookup must leave only leaf selections that can use the same first provider.
        // An alternate key, requirement, or second work item can make step order observable.
        if (work is not null && !CanFinishFromRoot(work.SelectionSet.Node, root, rootEntity, entityType))
        {
            return null;
        }

        _lookups.Clear();
        _schemas.Clear();
        _schemas.Add(root.SchemaName!);
        for (var i = 1; i < node.Steps.Count; i++)
        {
            if (node.Steps[i] is not OperationPlanStep { Lookup: { } lookup } step
                || !IsSupported(step)
                || !_schemas.Add(step.SchemaName!)
                || !step.Dependents.IsEmpty
                || !root.Dependents.Contains(step.Id)
                || step.RootSelectionSetId != entityId
                || !step.Target.Equals(path)
                || step.Type != entityType
                || !IsDirectLookup(lookup, root, rootEntity, entityType)
                || step.Definition.SelectionSet.Selections is not [FieldNode { SelectionSet: { } body } field]
                || !IsLeafSet(body)
                || !HasOnlyLookupRequirements(step, lookup, field))
            {
                return null;
            }

            _lookups.Add((step, field));
        }

        if (root.Dependents.Count != _lookups.Count)
        {
            return null;
        }

        _lookups.Sort(static (left, right) => string.CompareOrdinal(left.Step.SchemaName, right.Step.SchemaName));
        _key.Clear();
        AppendText(node.SchemaName);
        AppendNumber(index.NextId);
        AppendNumber(node.LastRequirementId);
        AppendNumber(node.Steps.NextId());
        AppendNumber(entityId);
        AppendNumber(root.RootSelectionSetId);
        AppendNumber(index.GetId(root.Definition.SelectionSet));
        AppendText(root.SchemaName!);
        AppendNumber(node.OperationStepDepths[root.Id]);
        AppendText(GetText(root.Definition.SelectionSet));
        AppendText(GetText(node.InternalOperationDefinition));
        AppendNumber(_lookups.Count);

        // The root-to-lookup edges are implicit. Outer selection-set IDs and lookup arguments
        // are local to each fetch; only the shared entity ID participates in unfinished work.
        foreach (var (step, field) in _lookups)
        {
            AppendText(step.SchemaName!);
            AppendNumber(node.OperationStepDepths[step.Id]);
            AppendLookup(step.Lookup!);
            AppendText(step.Target.ToString());
            AppendText(step.Source.ToString());
            AppendText(GetText(field.SelectionSet!));
        }

        if (work is not null)
        {
            AppendLookup(work.Lookup!);
            AppendNumber(work.ParentDepth);
            AppendText(GetText(work.SelectionSet.Node));
        }

        return _key.ToString();
    }

    private bool CanFinishFromRoot(
        SelectionSetNode remaining,
        OperationPlanStep root,
        SelectionSetNode rootEntity,
        FusionObjectTypeDefinition type)
    {
        foreach (var selection in remaining.Selections)
        {
            var field = (FieldNode)selection;
            if (!type.Fields.TryGetField(field.Name.Value, out var definition))
            {
                return false;
            }

            foreach (var source in definition.Sources.Members)
            {
                if (source.Requirements is not null || source.Provides is not null)
                {
                    return false;
                }

                if (source.IsExternal)
                {
                    continue;
                }

                var lookups = schema.GetPossibleLookupsOrdered(type, source.SchemaName);
                if (lookups is not [var lookup]
                    || !IsDirectLookup(lookup, root, rootEntity, type)
                    || lookup.Requirements.Selections.Any(key => remaining.Selections.Any(
                        field => ((FieldNode)field).Name.Value == ((FieldNode)key).Name.Value)))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private bool IsDirectLookup(
        Lookup lookup,
        OperationPlanStep root,
        SelectionSetNode rootEntity,
        FusionObjectTypeDefinition type)
        => lookup.SchemaName != root.SchemaName
            && lookup.FieldType == type
            && lookup.Path.IsEmpty
            && IsLeafSet(lookup.Requirements)
            && schema.TryGetBestDirectLookup(type, root.SchemaName!, lookup.SchemaName, out var direct)
            && ReferenceEquals(lookup, direct)
            && OperationPlanner.ContainsSelectionsAtPath(rootEntity, SelectionPath.Root, lookup.Requirements);

    private static bool TryGetWorkItem(Backlog backlog, out OperationWorkItem? work)
    {
        work = null;
        if (backlog.IsEmpty)
        {
            return true;
        }

        var rest = backlog.Pop(out var item);
        if (rest.IsEmpty && item is OperationWorkItem
            {
                Kind: OperationWorkItemKind.Lookup,
                Lookup: not null,
                Conditions.Length: 0,
                Dependents.IsEmpty: true,
                SourceSchemaNodePolicy: null,
                LookupOrderSplit: null,
                AllowSourceSchemaReentry: false
            } lookup)
        {
            work = lookup;
            return true;
        }

        return false;
    }

    private static bool IsSupported(OperationPlanStep step)
        => step.SchemaName is not null
            && step.EventStreamPlan is null
            && step.ParentDependencies.IsEmpty
            && step.Conditions.Length == 0
            && step.ConditionAlternatives.Length == 0
            && step.Definition is { Operation: OperationType.Query, Directives.Count: 0, VariableDefinitions.Count: 0 };

    private static bool IsLeafSet(SelectionSetNode set)
        => set.Selections.All(static selection => selection is FieldNode
        {
            SelectionSet: null,
            Arguments.Count: 0
        } field && (field.Directives.Count == 0
            || (field.Directives is [DirectiveNode { Arguments.Count: 0 } directive]
                && directive.Name.Value == "fusion__requirement")));

    private static bool HasOnlyLookupRequirements(OperationPlanStep step, Lookup lookup, FieldNode field)
    {
        if (field.Name.Value != lookup.FieldName
            || field.Alias is not null
            || field.Directives.Count != 0
            || field.Arguments.Count != lookup.Arguments.Length
            || step.Requirements.Count != lookup.Arguments.Length)
        {
            return false;
        }

        for (var i = 0; i < field.Arguments.Count; i++)
        {
            var argument = field.Arguments[i];
            if (argument.Name.Value != lookup.Arguments[i].Name
                || argument.Value is not VariableNode variable
                || !step.Requirements.TryGetValue(variable.Name.Value, out var requirement)
                || requirement.Key != variable.Name.Value
                || requirement.InternalAlias is not null
                || !requirement.ContextRoots.IsDefaultOrEmpty
                || !requirement.Path.Equals(step.Target)
                || !ReferenceEquals(requirement.Map, lookup.Fields[i])
                || !ReferenceEquals(requirement.Type, lookup.Arguments[i].Type))
            {
                return false;
            }
        }

        return true;
    }

    private string GetText(ISyntaxNode node)
        => _texts.GetValue(node, static syntax => syntax.ToString(indented: false));

    private void AppendLookup(Lookup lookup)
    {
        if (!_lookupIds.TryGetValue(lookup, out var id))
        {
            id = _lookupIds.Count;
            _lookupIds.Add(lookup, id);
        }

        AppendNumber(id);
    }

    private void AppendText(string text)
    {
        AppendNumber(text.Length);
        _key.Append(text);
    }

    private void AppendNumber(long number)
        => _key.Append(number.ToString(CultureInfo.InvariantCulture)).Append(':');
}
