using System.Diagnostics.CodeAnalysis;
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
    private readonly Dictionary<int, int> _stepIds = [];
    private readonly HashSet<uint> _wrapperIds = [];
    private readonly List<int> _edges = [];
    private readonly HashSet<string> _schemas = [with(StringComparer.Ordinal)];
    private readonly ConditionalWeakTable<ISyntaxNode, string> _texts = [];
    private readonly Dictionary<Lookup, int> _lookupIds = [with(ReferenceEqualityComparer.Instance)];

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
            || !TryGetEntityField(root.Definition.SelectionSet, out var rootField, out var rootEntity)
            || !TryGetEntityField(
                node.InternalOperationDefinition.SelectionSet,
                out var internalField,
                out var internalEntity)
            || GetResponseName(rootField) != GetResponseName(internalField)
            || !schema.QueryType.Fields.TryGetField(rootField.Name.Value, out var rootDefinition)
            || rootDefinition.Type.NamedType() is not FusionObjectTypeDefinition entityType
            || rootDefinition.Sources.Members.Any(static source => source.Provides is not null
                || source.Requirements is not null || source.SourceTypeName is not null))
        {
            return null;
        }

        var path = SelectionPath.Root.AppendField(GetResponseName(rootField));
        var entityId = index.GetId(rootEntity);
        var rootId = index.GetId(root.Definition.SelectionSet);
        var internalRootId = index.GetId(node.InternalOperationDefinition.SelectionSet);
        if (rootId == entityId
            || root.RootSelectionSetId != rootId
            || root.SelectionSets.Count != 2
            || !root.SelectionSets.Contains(rootId)
            || !root.SelectionSets.Contains(entityId)
            || index.GetId(internalEntity) != entityId)
        {
            return null;
        }

        _lookups.Clear();
        _wrapperIds.Clear();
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
                || index.GetId(body) != entityId
                || step.SelectionSets.Count != 2
                || !step.SelectionSets.Contains(entityId)
                || !HasUniqueLocalWrapper(step, index, rootId, internalRootId, entityId)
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
        _stepIds.Clear();
        _stepIds.Add(root.Id, 0);
        for (var i = 0; i < _lookups.Count; i++)
        {
            _stepIds.Add(_lookups[i].Step.Id, i + 1);
        }

        _key.Clear();
        AppendText(node.SchemaName);
        AppendNumber(index.NextId);
        AppendNumber(node.LastRequirementId);
        AppendNumber(node.Steps.NextId());
        AppendNumber(internalRootId);
        AppendText(GetText(node.InternalOperationDefinition));
        AppendNumber(node.Steps.Count);
        AppendStep(root, node);
        AppendNumber(rootId);
        AppendNumber(entityId);
        AppendText(GetText(root.Definition.SelectionSet));

        foreach (var (step, field) in _lookups)
        {
            AppendStep(step, node);
            AppendLookup(step.Lookup!);
            AppendNumber(step.RootSelectionSetId);
            // A wrapper is only identified by its owning fetch. No other selection can reference it.
            AppendNumber(-_stepIds[step.Id]);
            AppendText(GetText(field.SelectionSet!));
        }

        var backlog = node.Backlog;
        while (!backlog.IsEmpty)
        {
            backlog = backlog.Pop(out var item);
            if (item is not OperationWorkItem
                {
                    Kind: OperationWorkItemKind.Lookup,
                    Lookup: { } lookup,
                    Conditions.Length: 0,
                    Dependents.IsEmpty: true,
                    SourceSchemaNodePolicy: null,
                    LookupOrderSplit: null,
                    AllowSourceSchemaReentry: false
                } work
                || work.KeyProviderStepId != root.Id
                || !work.SelectionSet.Path.Equals(path)
                || work.SelectionSet.Type != entityType
                || work.SelectionSet.Id != entityId
                || !IsLeafSet(work.SelectionSet.Node)
                || !IsDirectLookup(lookup, root, rootEntity, entityType)
                || !CanFinishFromRoot(work.SelectionSet.Node, root, rootEntity, entityType))
            {
                return null;
            }

            _key.Append('W');
            AppendLookup(lookup);
            AppendNumber(work.SelectionSet.Id);
            AppendText(work.SelectionSet.Path.ToString());
            AppendNumber(_stepIds[work.KeyProviderStepId.Value]);
            AppendNumber(work.ParentDepth);
            AppendText(GetText(work.SelectionSet.Node));
        }

        return _key.ToString();
    }

    private void AppendStep(OperationPlanStep step, PlanNode node)
    {
        AppendText(step.SchemaName!);
        AppendNumber(node.OperationStepDepths[step.Id]);
        AppendText(step.Target.ToString());
        AppendText(step.Source.ToString());
        _edges.Clear();
        foreach (var dependent in step.Dependents)
        {
            _edges.Add(_stepIds[dependent]);
        }

        _edges.Sort();
        AppendNumber(_edges.Count);
        foreach (var edge in _edges)
        {
            AppendNumber(edge);
        }
    }

    private bool HasUniqueLocalWrapper(
        OperationPlanStep step,
        SelectionSetIndex index,
        uint rootId,
        uint internalRootId,
        uint entityId)
    {
        var wrapperId = index.GetId(step.Definition.SelectionSet);
        return wrapperId != rootId
            && wrapperId != internalRootId
            && wrapperId != entityId
            && step.SelectionSets.Contains(wrapperId)
            && _wrapperIds.Add(wrapperId);
    }

    private static bool TryGetEntityField(
        SelectionSetNode root,
        [NotNullWhen(true)] out FieldNode? entityField,
        [NotNullWhen(true)] out SelectionSetNode? entity)
    {
        entityField = null;
        entity = null;
        foreach (var selection in root.Selections)
        {
            if (selection is not FieldNode { Directives.Count: 0 } field)
            {
                return false;
            }

            if (field.SelectionSet is { } child)
            {
                if (entityField is not null || !IsLeafSet(child))
                {
                    return false;
                }

                entityField = field;
                entity = child;
            }
        }

        return entityField is not null && entity is not null;
    }

    private static string GetResponseName(FieldNode field)
        => field.Alias?.Value ?? field.Name.Value;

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
