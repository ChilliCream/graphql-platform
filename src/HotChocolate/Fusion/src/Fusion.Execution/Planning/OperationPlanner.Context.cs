using System.Collections.Immutable;
using HotChocolate.Execution;
using HotChocolate.Fusion.Converters;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Types.Rewriters;
using HotChocolate.Language;
using HotChocolate.Types;
using FusionNameNode = HotChocolate.Fusion.Language.NameNode;
using Lookup = HotChocolate.Fusion.Types.Metadata.Lookup;
using static HotChocolate.Fusion.Planning.SelectionPathWalker;

namespace HotChocolate.Fusion.Planning;

public sealed partial class OperationPlanner
{
    // Inlines the selections that the context paths of a field read into the steps that select the
    // context roots, and returns the roots of each context nearest first. The excluded step is the
    // existing step the field is merged into, or null if the field gets a new step. The aliases
    // minted for each context are added to contextAliases, and the alias registry of each context is
    // adopted. Returns null if the path of the field has no ancestor that sets one of the contexts.
    // A context whose root lies above the anchor of the planned deferred fragment is not inlined,
    // only its root is returned.
    private Dictionary<string, List<RequirementContextRoot>>? InlineContextRequirements(
        FieldRequirementWorkItem workItem,
        ProvidesReader providesReader,
        Lookup lookup,
        int dependentStepId,
        int stepDepth,
        OperationPlanStep? excludedStep,
        ref PlanNode current,
        SelectionSetIndexBuilder index,
        ref Backlog backlog,
        ref ImmutableList<PlanStep> steps,
        List<(int Provider, int Dependent)>? depthUpdates,
        RequirementAliasContext requirementAliases,
        Dictionary<string, ImmutableArray<RequirementFieldAlias>> contextAliases)
    {
        var contextRequirements =
            workItem.Selection.Field.Sources[current.SchemaName].Requirements!.ContextRequirements;
        var contextRoots = new Dictionary<string, List<RequirementContextRoot>>(StringComparer.Ordinal);
        var deferAnchorPath = workItem.Selection.Path.Equals(current.DeferAnchorPath)
            ? current.DeferAnchorPath
            : null;

        // The enumeration order of an immutable dictionary is not stable, and the order
        // decides how the planner allocates identifiers.
        foreach (var contextName in contextRequirements.Keys.Order(StringComparer.Ordinal))
        {
            if (FindContextRoots(workItem.Selection, current, index, contextName) is not { } candidates)
            {
                return null;
            }

            if (deferAnchorPath is not null && IsImportedContextRoot(candidates, deferAnchorPath, out var importedRoot))
            {
                // The incremental plan reads the context from the plan that encloses it.
                contextRoots.Add(contextName, [new RequirementContextRoot(contextName, importedRoot, [])]);
                continue;
            }

            var roots = new List<RequirementContextRoot>(candidates.Count);
            var contextAliasContext = new RequirementAliasContext(
                [],
                requirementAliases.Registry,
                aliasTypeConditions: true);

            contextRoots.Add(contextName, roots);

            // Selects the context fields of each root and settles the aliases of all roots.
            var candidateSelections = new SelectionSetNode[candidates.Count];

            for (var i = 0; i < candidates.Count; i++)
            {
                var (target, typeNames) = candidates[i];
                candidateSelections[i] = CreateContextSelections(contextRequirements[contextName], target, typeNames);

                MintSiblingCollisionAliases(
                    candidateSelections[i],
                    target.SelectionSetId,
                    index,
                    contextAliasContext);
            }

            var readsProvidedFields =
                candidates.Count == 1
                || GetSchemasWithProvides().Count == 0
                || CanReadContextRootsWithParent(
                    candidates,
                    candidateSelections,
                    providesReader,
                    workItem.SourceSchemaNodePolicy,
                    dependentStepId,
                    excludedStep,
                    current with { Steps = steps },
                    index,
                    contextAliasContext.Registry);

            for (var i = 0; i < candidates.Count; i++)
            {
                var (target, typeNames) = candidates[i];
                var selections = candidateSelections[i];

                roots.Add(new RequirementContextRoot(contextName, target.Path, typeNames));

                // The context may read nothing from the root type, for example when all of its
                // typed alternatives are on other types.
                if (selections.Selections.Count == 0)
                {
                    continue;
                }

                if (target.Path.IsRoot)
                {
                    steps = BindRootStepsToOperationRoot(steps, index, target.SelectionSetId);
                }

                // The candidate steps are read from the plan node, so it has to see the selections
                // that the previous candidates inlined.
                current = current with { Steps = steps };

                var leftover = TryInlineRequirements(
                    selections,
                    target with { ProvidesReader = providesReader, IgnoresProvidedFields = !readsProvidedFields },
                    workItem.SourceSchemaNodePolicy,
                    dependentStepId,
                    ref current,
                    excludedStep,
                    allowRequiringSchemaSteps: true,
                    index,
                    ref backlog,
                    ref steps,
                    depthUpdates,
                    contextAliasContext);

                if (leftover is not null && target.Path.IsRoot)
                {
                    // No lookup enters the operation root, so the selections that no root step took
                    // become a new root step of a schema that serves them.
                    index.Register(target.SelectionSetId, leftover);

                    backlog = backlog.Push(
                        new OperationWorkItem(
                            OperationWorkItemKind.Root,
                            new SelectionSet(
                                target.SelectionSetId,
                                leftover,
                                target.Type,
                                target.Path))
                        {
                            Dependents = ImmutableHashSet<int>.Empty.Add(dependentStepId),
                            ParentDepth = stepDepth,
                            Conditions = workItem.Conditions,
                            SourceSchemaNodePolicy = workItem.SourceSchemaNodePolicy
                        });
                }
                else if (leftover is not null)
                {
                    backlog = PushRequirementLeftover(
                        backlog,
                        index,
                        leftover,
                        target.SelectionSetId,
                        target.Type,
                        target.Path,
                        lookup.SchemaName,
                        ImmutableHashSet<int>.Empty.Add(dependentStepId),
                        depthUpdates is null ? stepDepth : workItem.ParentDepth,
                        workItem.Conditions,
                        workItem.SourceSchemaNodePolicy);
                }
            }

            requirementAliases.Adopt(contextAliasContext.Registry);

            if (contextAliasContext.Aliases.Count > 0)
            {
                contextAliases.Add(contextName, [.. contextAliasContext.Aliases]);
            }
        }

        return contextRoots;
    }

    // Checks that a step which selects a context root can read all selections of the root, for every
    // root. The operation root is skipped because it has no parent.
    private bool CanReadContextRootsWithParent(
        List<ContextRootCandidate> candidates,
        SelectionSetNode[] candidateSelections,
        ProvidesReader providesReader,
        SourceSchemaNodePlanningPolicy? sourceSchemaNodePolicy,
        int dependentStepId,
        OperationPlanStep? excludedStep,
        PlanNode current,
        SelectionSetIndexBuilder index,
        RequirementAliasRegistry aliasRegistry)
    {
        // The partitioner registers selection sets, which must not reach the index of the plan.
        var indexCopy = index.Build().ToBuilder();

        for (var i = 0; i < candidates.Count; i++)
        {
            var target = candidates[i].Target with { ProvidesReader = providesReader };
            var selections = candidateSelections[i];

            if (target.Path.IsRoot || selections.Selections.Count == 0)
            {
                continue;
            }

            RegisterRequirementSelectionSets(selections, indexCopy);

            var isReadable = false;

            foreach (var (step, _, _) in current.GetCandidateSteps(target.SelectionSetId))
            {
                if (!IsOrDependsOn(step, excludedStep, current.Steps)
                    && TryInlineSelectionSetIntoStep(
                        step,
                        target.SelectionSetId,
                        target.Type,
                        target.Path,
                        selections,
                        dependentStepId,
                        indexCopy,
                        new RequirementAliasContext([], aliasRegistry, aliasTypeConditions: true),
                        GetProvidesScope(current, step, target, indexCopy),
                        out _,
                        out var unresolvable,
                        out _,
                        treatSourceExternalAsUnresolvable: sourceSchemaNodePolicy is not null)
                    && unresolvable.IsEmpty)
                {
                    isReadable = true;
                    break;
                }
            }

            if (!isReadable)
            {
                return false;
            }
        }

        return true;
    }

    // A context is imported when its single complete root lies above the anchor of the deferred
    // fragment and the field that reads it is a direct child of that anchor.
    private static bool IsImportedContextRoot(
        List<ContextRootCandidate> candidates,
        SelectionPath deferAnchorPath,
        out SelectionPath rootPath)
    {
        if (candidates is [{ TypeNames.IsEmpty: true } candidate]
            && IsAboveDeferAnchor(candidate.Target.Path, deferAnchorPath))
        {
            rootPath = candidate.Target.Path;
            return true;
        }

        rootPath = SelectionPath.Root;
        return false;
    }

    private static bool IsAboveDeferAnchor(SelectionPath rootPath, SelectionPath deferAnchorPath)
        => rootPath.IsParentOfOrSame(deferAnchorPath) && !rootPath.Equals(deferAnchorPath);

    // Creates the selections a context reads from a candidate root. A candidate restricted to
    // types reads the selections of each type in a type condition.
    private SelectionSetNode CreateContextSelections(
        SelectionSetNode contextRequirement,
        RequirementTarget target,
        ImmutableArray<string> typeNames)
    {
        if (typeNames.IsEmpty)
        {
            return SelectAlternativesOfType(
                _mergeRewriter.Merge([contextRequirement], target.Type),
                target.Type);
        }

        var selections = new List<ISelectionNode>(typeNames.Length);

        foreach (var typeName in typeNames)
        {
            var type = _schema.Types.GetType(typeName, allowInaccessibleFields: true);
            var typeSelections = SelectAlternativesOfType(
                _mergeRewriter.Merge([contextRequirement], type),
                type);

            if (typeSelections.Selections.Count > 0)
            {
                selections.Add(
                    new InlineFragmentNode(null, new NamedTypeNode(typeName), [], typeSelections));
            }
        }

        return new SelectionSetNode(selections);
    }

    // Finds the ancestors of the selection that set the context for at least one of their possible
    // object types in the schema of the plan node, nearest first, or null if there is none. The
    // walk ends at the first ancestor whose possible object types all set the context, and that
    // candidate has no type names. Selection sets of the object of the selection are not ancestors.
    // The root of a query operation is the last ancestor.
    private List<ContextRootCandidate>? FindContextRoots(
        FieldSelection selection,
        PlanNode current,
        SelectionSetIndexBuilder index,
        string contextName)
    {
        var pathSegments = ReverseSelectionPath(
            current.InternalOperationDefinition,
            selection.Path,
            _schema,
            index,
            selection.SelectionSetId);

        if (pathSegments is null)
        {
            return null;
        }

        List<ContextRootCandidate>? candidates = null;
        var segmentLength = selection.Path.Length;
        var isOwnObject = true;

        while (pathSegments.TryPop(out var segment))
        {
            if (segment is InlineFragmentSegment { TypeCondition: null })
            {
                continue;
            }

            if (isOwnObject)
            {
                // The selection sets up to the field that selects the object of the selection
                // describe that object itself.
                isOwnObject = segment is not FieldSelectionSegment;
                segmentLength--;
                continue;
            }

            var (selectionSet, type) = segment switch
            {
                FieldSelectionSegment f => (f.Node.SelectionSet!, f.Field.Type.NamedType<IOutputTypeDefinition>()),
                InlineFragmentSegment f => (f.Node.SelectionSet, f.TypeCondition!),
                _ => throw new InvalidOperationException(
                    "Expected the path segment to either be a field or an inline fragment.")
            };

            var possibleTypes = _schema.GetPossibleTypes(type, includeInaccessible: true);
            var settingTypes = ImmutableArray.CreateBuilder<string>();

            foreach (var possibleType in possibleTypes)
            {
                if (_schema.SetsContext(possibleType, current.SchemaName, contextName))
                {
                    settingTypes.Add(possibleType.Name);
                }
            }

            if (settingTypes.Count > 0)
            {
                var isComplete = settingTypes.Count == possibleTypes.Length;
                var target = new RequirementTarget(
                    index.GetId(selectionSet),
                    type,
                    selection.Path.Slice(segmentLength));

                candidates ??= [];
                candidates.Add(new ContextRootCandidate(target, isComplete ? [] : settingTypes.ToImmutable()));

                if (isComplete)
                {
                    return candidates;
                }
            }

            segmentLength--;
        }

        // Only a query operation can use its root as the context root.
        var operationDefinition = current.InternalOperationDefinition;

        if (operationDefinition.Operation == OperationType.Query
            && !selection.Path.IsRoot
            && _schema.SetsContext(_schema.QueryType, current.SchemaName, contextName))
        {
            candidates ??= [];
            candidates.Add(
                new ContextRootCandidate(
                    new RequirementTarget(
                        index.GetId(operationDefinition.SelectionSet),
                        _schema.QueryType,
                        SelectionPath.Root),
                    []));
        }

        return candidates;
    }

    // Gives the query root steps the selection set ID of the operation root, so that the steps
    // are found as candidates for selections inlined into the root.
    private static ImmutableList<PlanStep> BindRootStepsToOperationRoot(
        ImmutableList<PlanStep> steps,
        SelectionSetIndexBuilder index,
        uint rootSelectionSetId)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            if (steps[i] is OperationPlanStep step
                && step.Lookup is null
                && step.Target.IsRoot
                && step.Definition.Operation == OperationType.Query
                && step.RootSelectionSetId != rootSelectionSetId)
            {
                index.Register(rootSelectionSetId, step.Definition.SelectionSet);

                steps = steps.SetItem(
                    i,
                    step with
                    {
                        RootSelectionSetId = rootSelectionSetId,
                        SelectionSets = SelectionSetIndexer.CreateIdSet(step.Definition.SelectionSet, index)
                    });
            }
        }

        return steps;
    }

    // Drops the typed alternatives of a context path that no possible type of the root can take.
    private SelectionSetNode SelectAlternativesOfType(
        SelectionSetNode selectionSet,
        ITypeDefinition rootType)
    {
        List<ISelectionNode>? selections = null;
        var rootTypes = _schema.GetPossibleTypes(rootType, includeInaccessible: true);

        for (var i = 0; i < selectionSet.Selections.Count; i++)
        {
            var selection = selectionSet.Selections[i];

            if (selection is InlineFragmentNode { TypeCondition: { } typeCondition }
                && !_schema.GetPossibleTypes(
                    _schema.Types.GetType(typeCondition.Name.Value, allowInaccessibleFields: true),
                    includeInaccessible: true).Any(rootTypes.Contains))
            {
                selections ??= [.. selectionSet.Selections.Take(i)];
                continue;
            }

            selections?.Add(selection);
        }

        return selections is null ? selectionSet : new SelectionSetNode(selections);
    }

    // Replaces the first segment of every context path, at any depth of the value selection, whose
    // field was aliased in the step of the context root with a segment that names the alias. Entity
    // paths are not changed, and a node in which no path changed is returned as the same instance.
    private static T RewriteContextAliases<T>(
        T node,
        Dictionary<string, ImmutableArray<RequirementFieldAlias>> contextAliases)
        where T : IFieldSelectionMapSyntaxNode
        => (T)RewriteContextAliasNode(node, contextAliases);

    private static IFieldSelectionMapSyntaxNode RewriteContextAliasNode(
        IFieldSelectionMapSyntaxNode node,
        Dictionary<string, ImmutableArray<RequirementFieldAlias>> contextAliases)
    {
        switch (node)
        {
            case PathNode path:
                return RewriteContextPath(path, contextAliases);

            case PathObjectValueSelectionNode pathObject:
            {
                var path = RewriteContextPath(pathObject.Path, contextAliases);
                var value = RewriteContextAliases(pathObject.ObjectValueSelection, contextAliases);

                return ReferenceEquals(path, pathObject.Path)
                    && ReferenceEquals(value, pathObject.ObjectValueSelection)
                    ? pathObject
                    : new PathObjectValueSelectionNode(
                        pathObject.Location,
                        path,
                        value);
            }

            case PathListValueSelectionNode pathList:
            {
                var path = RewriteContextPath(pathList.Path, contextAliases);
                var value = RewriteContextAliases(pathList.ListValueSelection, contextAliases);

                return ReferenceEquals(path, pathList.Path)
                    && ReferenceEquals(value, pathList.ListValueSelection)
                    ? pathList
                    : new PathListValueSelectionNode(
                        pathList.Location,
                        path,
                        value);
            }

            case ListValueSelectionNode list:
                var element = RewriteContextAliases(list.ElementSelection, contextAliases);

                return ReferenceEquals(element, list.ElementSelection)
                    ? list
                    : new ListValueSelectionNode(list.Location, element);

            case ChoiceValueSelectionNode choice:
            {
                ImmutableArray<IValueSelectionNode>.Builder? branches = null;

                for (var i = 0; i < choice.Branches.Length; i++)
                {
                    var branch = RewriteContextAliases(choice.Branches[i], contextAliases);

                    if (branches is null && !ReferenceEquals(branch, choice.Branches[i]))
                    {
                        branches = ImmutableArray.CreateBuilder<IValueSelectionNode>(choice.Branches.Length);
                        branches.AddRange(choice.Branches.Take(i));
                    }

                    branches?.Add(branch);
                }

                return branches is null
                    ? choice
                    : new ChoiceValueSelectionNode(choice.Location, branches.ToImmutable());
            }

            case ObjectValueSelectionNode objectValue:
            {
                ImmutableArray<ObjectFieldSelectionNode>.Builder? fields = null;

                for (var i = 0; i < objectValue.Fields.Length; i++)
                {
                    var field = objectValue.Fields[i];
                    var rewritten = field;

                    if (field.ValueSelection is { } valueSelection)
                    {
                        var value = RewriteContextAliases(valueSelection, contextAliases);

                        if (!ReferenceEquals(value, valueSelection))
                        {
                            rewritten = new ObjectFieldSelectionNode(
                                field.Location,
                                field.Name,
                                field.Arguments,
                                value);
                        }
                    }

                    if (fields is null && !ReferenceEquals(rewritten, field))
                    {
                        fields = ImmutableArray.CreateBuilder<ObjectFieldSelectionNode>(objectValue.Fields.Length);
                        fields.AddRange(objectValue.Fields.Take(i));
                    }

                    fields?.Add(rewritten);
                }

                return fields is null
                    ? objectValue
                    : new ObjectValueSelectionNode(objectValue.Location, fields.ToImmutable());
            }

            case CoalesceValueSelectionNode coalesce:
                return RewriteContextAliases(coalesce.Branches, contextAliases)
                    is { } coalesceBranches
                    ? new CoalesceValueSelectionNode(coalesce.Location, coalesceBranches)
                    : coalesce;

            case FunctionCallNode call:
            {
                var receiver = RewriteContextAliases(call.Receiver, contextAliases);
                var arguments = RewriteContextAliases(call.Arguments, contextAliases);

                return ReferenceEquals(receiver, call.Receiver) && arguments is null
                    ? call
                    : new FunctionCallNode(
                        call.Location,
                        receiver,
                        call.Name,
                        arguments ?? call.Arguments);
            }

            case FunctionCallPathNode path:
            {
                var receiver = RewriteContextAliases(path.Receiver, contextAliases);
                return ReferenceEquals(receiver, path.Receiver)
                    ? path
                    : new FunctionCallPathNode(path.Location, receiver, path.PathSegment);
            }

            case FunctionCallObjectValueSelectionNode obj:
            {
                var receiver = RewriteContextAliases(obj.Receiver, contextAliases);
                var selection = RewriteContextAliases(obj.ObjectValueSelection, contextAliases);
                return ReferenceEquals(receiver, obj.Receiver)
                    && ReferenceEquals(selection, obj.ObjectValueSelection)
                    ? obj
                    : new FunctionCallObjectValueSelectionNode(obj.Location, receiver, selection);
            }

            case FunctionCallListValueSelectionNode list:
            {
                var receiver = RewriteContextAliases(list.Receiver, contextAliases);
                var selection = RewriteContextAliases(list.ListValueSelection, contextAliases);
                return ReferenceEquals(receiver, list.Receiver)
                    && ReferenceEquals(selection, list.ListValueSelection)
                    ? list
                    : new FunctionCallListValueSelectionNode(list.Location, receiver, selection);
            }

            case LambdaNode lambda:
                var body = RewriteContextAliases(lambda.Body, contextAliases);
                return ReferenceEquals(body, lambda.Body)
                    ? lambda
                    : new LambdaNode(lambda.Location, lambda.Parameter, body);

            case FunctionArgumentListNode list:
                return RewriteContextAliases(list.Items, contextAliases) is { } items
                    ? new FunctionArgumentListNode(list.Location, items)
                    : list;

            case FunctionArgumentObjectNode obj:
                return RewriteContextAliases(obj.Fields, contextAliases) is { } argumentFields
                    ? new FunctionArgumentObjectNode(obj.Location, argumentFields)
                    : obj;

            case FunctionArgumentObjectFieldNode field:
            {
                var value = RewriteContextAliases(field.Value, contextAliases);
                return ReferenceEquals(value, field.Value)
                    ? field
                    : new FunctionArgumentObjectFieldNode(field.Location, field.Name, value);
            }

            default:
                return node;
        }
    }

    private static ImmutableArray<T>? RewriteContextAliases<T>(
        ImmutableArray<T> nodes,
        Dictionary<string, ImmutableArray<RequirementFieldAlias>> contextAliases)
        where T : IFieldSelectionMapSyntaxNode
    {
        ImmutableArray<T>.Builder? rewritten = null;

        for (var i = 0; i < nodes.Length; i++)
        {
            var node = RewriteContextAliases(nodes[i], contextAliases);

            if (rewritten is null && !ReferenceEquals(node, nodes[i]))
            {
                rewritten = ImmutableArray.CreateBuilder<T>(nodes.Length);
                rewritten.AddRange(nodes.AsSpan()[..i]);
            }

            rewritten?.Add(node);
        }

        return rewritten?.MoveToImmutable();
    }

    private static PathNode RewriteContextPath(
        PathNode path,
        Dictionary<string, ImmutableArray<RequirementFieldAlias>> contextAliases)
    {
        if (path.ContextName is not { } contextName
            || !ValueSelectionToSelectionSetRewriter.IsParentContext(contextName.Value)
            || !contextAliases.TryGetValue(contextName.Value, out var aliases))
        {
            return path;
        }

        var segment = path.PathSegment;
        var key = new RequirementFieldSelectionKey(
            segment.FieldName.Value,
            FieldSelectionMapValueNodeConverter.Convert(segment.Arguments));

        foreach (var fieldAlias in aliases)
        {
            if (fieldAlias.Key.Equals(key))
            {
                return new PathNode(
                    path.Location,
                    contextName,
                    new PathSegmentNode(
                        segment.Location,
                        new FusionNameNode(fieldAlias.Alias),
                        [],
                        segment.TypeName,
                        segment.PathSegment),
                    path.TypeName);
            }
        }

        return path;
    }

    private static ImmutableArray<RequirementContextRoot> GetRequirementContextRoots(
        IValueSelectionNode fieldSelectionMap,
        Dictionary<string, List<RequirementContextRoot>>? contextRoots)
    {
        if (contextRoots is not { Count: > 0 })
        {
            return [];
        }

        var names = new List<string>();
        CollectContextNames(fieldSelectionMap, names);

        if (names.Count == 0)
        {
            return [];
        }

        var builder = ImmutableArray.CreateBuilder<RequirementContextRoot>();

        foreach (var name in names)
        {
            builder.AddRange(contextRoots[name]);
        }

        return builder.ToImmutable();
    }

    private static void CollectContextNames(IFieldSelectionMapSyntaxNode node, List<string> names)
    {
        if (node is PathNode { ContextName: { } contextName }
            && ValueSelectionToSelectionSetRewriter.IsParentContext(contextName.Value)
            && !names.Contains(contextName.Value, StringComparer.Ordinal))
        {
            names.Add(contextName.Value);
        }

        foreach (var child in node.GetNodes())
        {
            CollectContextNames(child, names);
        }
    }

    // Gets the roots of the requirement that the incremental plan of the descriptor imports from
    // the enclosing scope. They are the single complete roots above the anchor of a requirement
    // that sits at the anchor.
    private static List<RequirementContextRoot> GetImportedContextRoots(
        IncrementalPlanDescriptor descriptor,
        OperationRequirement requirement)
    {
        var imported = new List<RequirementContextRoot>();

        if (descriptor.Operation.Operation != OperationType.Query
            || requirement.ContextRoots.IsDefaultOrEmpty
            || !requirement.Path.Equals(descriptor.Path))
        {
            return imported;
        }

        foreach (var contextRoot in requirement.ContextRoots)
        {
            if (contextRoot.TypeNames.IsEmpty
                && IsAboveDeferAnchor(contextRoot.Path, descriptor.Path)
                && requirement.ContextRoots.Count(r => r.Name.Equals(contextRoot.Name, StringComparison.Ordinal)) == 1)
            {
                imported.Add(contextRoot);
            }
        }

        return imported;
    }

    // Inlines the selections that the requirements of the incremental plan read from imported
    // contexts into the steps of the enclosing scopes that select the context roots, and records
    // those steps as the parent steps of the requirements. Returns whether a requirement imports a
    // context.
    private bool LiftParentContextRoots(
        IncrementalPlanDescriptor descriptor,
        ImmutableList<PlanStep> incrementalPlanSteps,
        ParentPlanContext parentContext,
        PlanContextGraph contextGraph,
        Func<ParentPlanContext, ScopeState> scopeStateFor,
        List<LiftedDeferRequirement> lifted)
    {
        var importsContext = false;

        foreach (var step in incrementalPlanSteps)
        {
            if (step is not OperationPlanStep consumer)
            {
                continue;
            }

            foreach (var (_, requirement) in consumer.Requirements)
            {
                var importedRoots = GetImportedContextRoots(descriptor, requirement);

                if (importedRoots.Count == 0)
                {
                    continue;
                }

                // A requirement takes its value from a single scope.
                if (importedRoots.Count != requirement.ContextRoots.Length)
                {
                    throw CreateUnsatisfiableDeferRequirementException(
                        consumer,
                        requirement,
                        "the requirement reads contexts from the enclosing scope and from the incremental plan");
                }

                var contextSelections =
                    ValueSelectionToSelectionSetRewriter.RewriteContextPaths([requirement.Map]);

                foreach (var importedRoot in importedRoots)
                {
                    var provider =
                        contextSelections.TryGetValue(importedRoot.Name, out var selections)
                            ? TryInlineContextRootInEnclosingScopes(
                                importedRoot.Path,
                                selections,
                                consumer.SchemaName,
                                parentContext,
                                contextGraph,
                                scopeStateFor)
                            : null;

                    if (provider is not { } resolvedProvider)
                    {
                        throw CreateUnsatisfiableDeferRequirementException(
                            consumer,
                            requirement,
                            $"no parent-reachable subgraph provides the context '{importedRoot.Name}'");
                    }

                    lifted.Add(new LiftedDeferRequirement(requirement, consumer.Id, resolvedProvider.StepId)
                    {
                        Scope = resolvedProvider.Scope
                    });
                    importsContext = true;
                }
            }
        }

        return importsContext;
    }

    private (int StepId, ScopeState Scope)? TryInlineContextRootInEnclosingScopes(
        SelectionPath rootPath,
        SelectionSetNode selections,
        string? preferredSchemaName,
        ParentPlanContext parentContext,
        PlanContextGraph contextGraph,
        Func<ParentPlanContext, ScopeState> scopeStateFor)
    {
        for (var scope = parentContext; scope is not null; scope = contextGraph.GetEnclosingScope(scope))
        {
            var scopeState = scopeStateFor(scope);
            var schemaNames = scopeState.Steps
                .OfType<OperationPlanStep>()
                .Select(step => step.SchemaName)
                .Where(schemaName => schemaName is not null)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(schemaName => !string.Equals(schemaName, preferredSchemaName, StringComparison.Ordinal))
                .ToList();

            foreach (var schemaName in schemaNames)
            {
                if (TryInlineDeferRequirementInScope(
                    rootPath,
                    _ => selections,
                    schemaName!,
                    scopeState,
                    out var parentStepId,
                    out _))
                {
                    return (parentStepId, scopeState);
                }
            }
        }

        return null;
    }

    private readonly record struct ContextRootCandidate(
        RequirementTarget Target,
        ImmutableArray<string> TypeNames);
}
