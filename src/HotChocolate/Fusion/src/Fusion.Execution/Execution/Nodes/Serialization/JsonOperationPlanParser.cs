using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.ApolloFederation;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Planning;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Types;
using HotChocolate.Fusion.Types.Directives;
using HotChocolate.Language;
using HotChocolate.Types;
using StringValueNode = HotChocolate.Language.StringValueNode;
using IValueNode = HotChocolate.Language.IValueNode;

namespace HotChocolate.Fusion.Execution.Nodes.Serialization;

/// <summary>
/// Turns a JSON-encoded operation plan back into a living <see cref="OperationPlan"/>
/// object, including the original GraphQL operation, every execution node, the
/// dependency graph that connects them, and the policy plan.
/// </summary>
#pragma warning disable RCS1043 // The Nitro build can supply the other part.
public sealed partial class JsonOperationPlanParser : OperationPlanParser
#pragma warning restore RCS1043
{
    private readonly OperationCompiler _operationCompiler;
    private readonly IPolicyResolver _policyResolver;

    /// <summary>
    /// Initializes a new instance of <see cref="JsonOperationPlanParser"/>.
    /// </summary>
    /// <param name="operationCompiler">
    /// The compiler used to compile parsed operation definitions.
    /// </param>
    /// <param name="policyResolver">
    /// The resolver that looks up the policies of the policy plan by directive and policy name.
    /// </param>
    public JsonOperationPlanParser(OperationCompiler operationCompiler, IPolicyResolver policyResolver)
    {
        ArgumentNullException.ThrowIfNull(operationCompiler);
        ArgumentNullException.ThrowIfNull(policyResolver);

        _operationCompiler = operationCompiler;
        _policyResolver = policyResolver;
    }

    /// <inheritdoc />
    public override OperationPlan Parse(ReadOnlyMemory<byte> planSourceText)
    {
        using var document = JsonDocument.Parse(planSourceText);
        var rootElement = document.RootElement;
        var searchSpace = 0;
        var expandedNodes = 0;

        var id = rootElement.GetProperty("id").GetString()!;
        var operation = ParseOperation(rootElement.GetProperty("operation"));

        if (rootElement.TryGetProperty("searchSpace", out var searchSpaceElement))
        {
            searchSpace = searchSpaceElement.GetInt32();
        }

        if (rootElement.TryGetProperty("expandedNodes", out var expandedNodesElement))
        {
            expandedNodes = expandedNodesElement.GetInt32();
        }

        var nodes = ParseNodes(rootElement.GetProperty("nodes"), operation);

        var deliveryGroups = ImmutableArray<DeliveryGroup>.Empty;
        var incrementalPlans = ImmutableArray<IncrementalPlan>.Empty;
        var deliveryGroupMap = new Dictionary<int, DeliveryGroup>();

        if (rootElement.TryGetProperty("deliveryGroups", out var deliveryGroupsElement))
        {
            deliveryGroups = ParseDeliveryGroups(deliveryGroupsElement, deliveryGroupMap);
        }

        if (rootElement.TryGetProperty("incrementalPlans", out var incrementalPlansElement))
        {
            incrementalPlans = ParseIncrementalPlans(incrementalPlansElement, deliveryGroupMap);
        }

        var policies = PolicyPlan.Empty;

        if (rootElement.TryGetProperty("policies", out var policiesElement))
        {
            policies = ParsePolicies(policiesElement, operation, incrementalPlans);
        }

        // Root nodes are the entry points of the execution plan. A node is a
        // root when it has no dependencies at all, meaning the executor can
        // start it immediately without waiting for other nodes to finish.
        return OperationPlan.Create(
            id,
            operation,
            [.. nodes.Where(n => n.Dependencies.Length == 0 && n.OptionalDependencies.Length == 0)],
            nodes,
            deliveryGroups,
            incrementalPlans,
            policies,
            searchSpace,
            expandedNodes);
    }

    private PolicyPlan ParsePolicies(
        JsonElement policiesElement,
        Operation operation,
        ImmutableArray<IncrementalPlan> incrementalPlans)
    {
        var policiesByName = new Dictionary<(string DirectiveName, string? PolicyName), IPolicy>();
        var descriptors = ImmutableArray.CreateBuilder<PolicyDescriptor>();

        foreach (var descriptorElement in policiesElement.GetProperty("descriptors").EnumerateArray())
        {
            var directiveName = descriptorElement.GetProperty("directiveName").GetString()!;
            var policyName = descriptorElement.TryGetProperty("policyName", out var policyNameElement)
                ? policyNameElement.GetString()
                : null;

            var scopes = ImmutableArray<ImmutableArray<string>>.Empty;

            if (descriptorElement.TryGetProperty("scopes", out var scopesElement))
            {
                var scopesBuilder = ImmutableArray.CreateBuilder<ImmutableArray<string>>();

                foreach (var groupElement in scopesElement.EnumerateArray())
                {
                    scopesBuilder.Add([.. groupElement.EnumerateArray().Select(e => e.GetString()!)]);
                }

                scopes = scopesBuilder.ToImmutable();
            }

            // Policies are shared per directive and policy name, as at planning time.
            if (!policiesByName.TryGetValue((directiveName, policyName), out var policy))
            {
                policy = _policyResolver.Resolve(policyName ?? string.Empty, directiveName)
                    ?? new UnresolvedPolicy(directiveName, policyName);
                policiesByName.Add((directiveName, policyName), policy);
            }

            var selection = ResolveSelection(
                descriptorElement.GetProperty("selection"),
                operation,
                incrementalPlans);

            descriptors.Add(new PolicyDescriptor(directiveName, policyName, scopes, selection, policy));
        }

        var variables = ImmutableArray.CreateBuilder<PolicyVariable>();
        var variablesByName = new Dictionary<string, PolicyVariable>(StringComparer.Ordinal);

        foreach (var variableElement in policiesElement.GetProperty("variables").EnumerateArray())
        {
            var name = variableElement.GetProperty("name").GetString()!;
            var selections = ImmutableArray<Selection>.Empty;
            var operands = ImmutableArray<PolicyVariable>.Empty;

            if (variableElement.TryGetProperty("selections", out var selectionsElement))
            {
                var selectionsBuilder = ImmutableArray.CreateBuilder<Selection>();

                foreach (var selectionElement in selectionsElement.EnumerateArray())
                {
                    selectionsBuilder.Add(ResolveSelection(selectionElement, operation, incrementalPlans));
                }

                selections = selectionsBuilder.ToImmutable();
            }

            if (variableElement.TryGetProperty("operands", out var operandsElement))
            {
                var operandsBuilder = ImmutableArray.CreateBuilder<PolicyVariable>();

                foreach (var operandElement in operandsElement.EnumerateArray())
                {
                    var operandName = operandElement.GetString()!;

                    if (!variablesByName.TryGetValue(operandName, out var operand))
                    {
                        throw ThrowHelper.PolicyPlanOperandNotFound(name, operandName);
                    }

                    operandsBuilder.Add(operand);
                }

                operands = operandsBuilder.ToImmutable();
            }

            var variable = new PolicyVariable(name, selections, operands);
            variables.Add(variable);
            variablesByName[name] = variable;
        }

        return new PolicyPlan(descriptors.ToImmutable(), variables.ToImmutable());
    }

    private Selection ResolveSelection(
        JsonElement referenceElement,
        Operation rootOperation,
        ImmutableArray<IncrementalPlan> incrementalPlans)
    {
        var operation = rootOperation;

        if (referenceElement.TryGetProperty("incrementalPlan", out var incrementalPlanElement))
        {
            var index = incrementalPlanElement.GetInt32();

            if ((uint)index >= (uint)incrementalPlans.Length)
            {
                throw ThrowHelper.PolicyPlanIncrementalPlanNotFound(index);
            }

            operation = incrementalPlans[index].Operation;
        }

        var pathText = referenceElement.GetProperty("path").GetString()!;
        var path = SelectionPath.Parse(pathText);

        // The path is walked from the root selection set through the selection sets it names.
        Selection? selection = null;
        var selectionSet = (SelectionSet?)operation.RootSelectionSet;

        for (var i = 0; i < path.Length; i++)
        {
            var segment = path[i];

            if (segment.Kind is SelectionPathSegmentKind.Field)
            {
                if (selectionSet is null && selection is { NamedType: IObjectTypeDefinition })
                {
                    selectionSet = selection.GetSelectionSet();
                }

                if (selectionSet is null || !selectionSet.TryGetSelection(segment.Name, out selection))
                {
                    throw ThrowHelper.PolicyPlanSelectionNotFound(pathText);
                }

                selectionSet = null;
            }
            else
            {
                if (selection is null
                    || selectionSet is not null
                    || !_operationCompiler.Schema.Types.TryGetType(segment.Name, allowInaccessibleFields: true, out var type)
                    || type is not IComplexTypeDefinition complexType
                    || selection.GetSelectionSet(complexType) is not { } typeSelectionSet)
                {
                    throw ThrowHelper.PolicyPlanSelectionNotFound(pathText);
                }

                selectionSet = typeSelectionSet;
            }
        }

        if (selection is null || selectionSet is not null)
        {
            throw ThrowHelper.PolicyPlanSelectionNotFound(pathText);
        }

        return selection;
    }

    private static ImmutableArray<RequirementContextRoot> ParseContextRoots(JsonElement requirementElement)
    {
        if (!requirementElement.TryGetProperty("contextRoots", out var contextRootsElement))
        {
            return [];
        }

        var builder = ImmutableArray.CreateBuilder<RequirementContextRoot>();

        foreach (var contextRootElement in contextRootsElement.EnumerateArray())
        {
            var typeNames = ImmutableArray<string>.Empty;

            if (contextRootElement.TryGetProperty("types", out var typesElement))
            {
                var typeNamesBuilder = ImmutableArray.CreateBuilder<string>();

                foreach (var typeElement in typesElement.EnumerateArray())
                {
                    typeNamesBuilder.Add(typeElement.GetString()!);
                }

                typeNames = typeNamesBuilder.ToImmutable();
            }

            builder.Add(new RequirementContextRoot(
                contextRootElement.GetProperty("name").GetString()!,
                SelectionPath.Parse(contextRootElement.GetProperty("path").GetString()!),
                typeNames));
        }

        return builder.ToImmutable();
    }

    private static ImmutableArray<DeliveryGroup> ParseDeliveryGroups(
        JsonElement deliveryGroupsElement,
        Dictionary<int, DeliveryGroup> deliveryGroupMap)
    {
        // Phase 1: Construct every DeliveryGroup without resolving parent references.
        // Parents are captured as numeric ids for the second pass because a parent
        // may appear after its child in the serialized array.
        var ordered = new List<(DeliveryGroup Usage, int? ParentId)>();

        foreach (var groupElement in deliveryGroupsElement.EnumerateArray())
        {
            var deferId = groupElement.GetProperty("id").GetInt32();
            var path = SelectionPath.Parse(groupElement.GetProperty("path").GetString()!);

            string? label = null;
            if (groupElement.TryGetProperty("label", out var labelElement))
            {
                label = labelElement.GetString();
            }

            string? ifVariable = null;
            if (groupElement.TryGetProperty("ifVariable", out var ifVarElement)
                && ifVarElement.ValueKind == JsonValueKind.String)
            {
                ifVariable = ifVarElement.GetString()!.TrimStart('$');
            }

            int? parentId = null;
            if (groupElement.TryGetProperty("parentId", out var parentIdElement)
                && parentIdElement.ValueKind == JsonValueKind.Number)
            {
                parentId = parentIdElement.GetInt32();
            }

            var deliveryGroup = new DeliveryGroup(label, Parent: null, DeferConditionIndex: 0)
            {
                Id = deferId,
                Path = path,
                IfVariable = ifVariable
            };

            ordered.Add((deliveryGroup, parentId));
            deliveryGroupMap[deferId] = deliveryGroup;
        }

        // Phase 2: Resolve every parent id against the map and rebuild the
        // records so their Parent references point at the canonical instances.
        // Update the map so incremental plans and the returned collection share
        // the same DeliveryGroup instances.
        var builder = ImmutableArray.CreateBuilder<DeliveryGroup>(ordered.Count);

        foreach (var (usage, parentId) in ordered)
        {
            var resolved = parentId is null
                ? usage
                : usage with { Parent = deliveryGroupMap[parentId.Value] };

            deliveryGroupMap[usage.Id] = resolved;
            builder.Add(resolved);
        }

        return builder.MoveToImmutable();
    }

    private ImmutableArray<IncrementalPlan> ParseIncrementalPlans(
        JsonElement incrementalPlansElement,
        Dictionary<int, DeliveryGroup> deliveryGroupMap)
    {
        var builder = ImmutableArray.CreateBuilder<IncrementalPlan>();

        foreach (var incrementalPlanElement in incrementalPlansElement.EnumerateArray())
        {
            var deliveryGroupIdsElement = incrementalPlanElement.GetProperty("deliveryGroupIds");
            var incrementalPlanDeliveryGroupsBuilder = ImmutableArray.CreateBuilder<DeliveryGroup>();

            foreach (var idElement in deliveryGroupIdsElement.EnumerateArray())
            {
                incrementalPlanDeliveryGroupsBuilder.Add(deliveryGroupMap[idElement.GetInt32()]);
            }

            var incrementalPlanOperation = ParseOperation(incrementalPlanElement.GetProperty("operation"));

            var incrementalPlanNodes = incrementalPlanElement.TryGetProperty("nodes", out var incrementalPlanNodesElement)
                ? ParseNodes(incrementalPlanNodesElement, incrementalPlanOperation)
                : [];

            var rootIncrementalPlanNodes = incrementalPlanNodes
                .Where(n => n.Dependencies.Length == 0 && n.OptionalDependencies.Length == 0)
                .ToImmutableArray();

            var incrementalPlanRequirements = ImmutableArray<OperationRequirement>.Empty;

            if (incrementalPlanElement.TryGetProperty("requirements", out var requirementsElement))
            {
                var requirementsBuilder = ImmutableArray.CreateBuilder<OperationRequirement>();

                foreach (var requirementElement in requirementsElement.EnumerateArray())
                {
                    var requirementName = requirementElement.GetProperty("name").GetString()!;
                    var requirementType = requirementElement.GetProperty("type").GetString()!;
                    var requirementPath = requirementElement.GetProperty("path").GetString()!;
                    var internalAlias =
                        requirementElement.TryGetProperty("internalAlias", out var internalAliasElement)
                            ? internalAliasElement.GetString()
                            : null;
                    var selectionMap = requirementElement.GetProperty("selectionMap").GetString()!;
                    var requirementTypeNode = Utf8GraphQLParser.Syntax.ParseTypeReference(requirementType);

                    requirementsBuilder.Add(new OperationRequirement(
                        requirementName,
                        requirementTypeNode,
                        SelectionPath.Parse(requirementPath),
                        FieldSelectionMapParser.Parse(selectionMap),
                        ParseContextRoots(requirementElement),
                        internalAlias));
                }

                incrementalPlanRequirements = requirementsBuilder.ToImmutable();
            }

            var incrementalPlan = new IncrementalPlan(
                incrementalPlanOperation,
                rootIncrementalPlanNodes,
                incrementalPlanNodes,
                incrementalPlanDeliveryGroupsBuilder.ToImmutable(),
                incrementalPlanRequirements)
            {
                ParentNodeId = incrementalPlanElement.GetProperty("parentNodeId").GetInt32()
            };

            builder.Add(incrementalPlan);
        }

        return builder.ToImmutable();
    }

    private Operation ParseOperation(JsonElement operationElement)
    {
        var sourceText = operationElement.GetProperty("document").GetString()!;
        var id = operationElement.GetProperty("id").GetString()!;
        var hash = operationElement.GetProperty("hash").GetString()!;

        if (!operationElement.TryGetProperty("shortHash", out var shortHashElement))
        {
            throw new InvalidOperationException(
                "The shortHash is required on the operation of a valid operation plan.");
        }

        var shortHash = shortHashElement.GetString()!;

        var document = Utf8GraphQLParser.Parse(sourceText, ParserOptions.Trusted);
        var operationDefinition = document.Definitions.OfType<OperationDefinitionNode>().SingleOrDefault();

        if (operationDefinition is null)
        {
            throw ThrowHelper.SingleOperationRequired();
        }

        return _operationCompiler.Compile(id, hash, shortHash, operationDefinition);
    }

#if NITRO
    static partial void TryParseConnectorNode(
        string? nodeType,
        JsonElement nodeElement,
        int id,
        Operation operation,
        FusionSchemaDefinition schema,
        ref ExecutionNode? node);
#endif

    private ImmutableArray<ExecutionNode> ParseNodes(JsonElement nodesElement, Operation operation)
    {
        // Phase 1: Read every JSON node element into a lightweight intermediate
        // object. We do not create real execution nodes yet because we first need
        // to know which operations belong to the same batch group.
        var parsedNodes = new List<ParsedNodeInfo>();

        foreach (var nodeElement in nodesElement.EnumerateArray())
        {
            var nodeType = nodeElement.GetProperty("type").GetString();
            var id = nodeElement.GetProperty("id").GetInt32();

            var schema = _operationCompiler.Schema;

            switch (nodeType)
            {
                case "Operation":
                    parsedNodes.Add(ParseOperationNodeInfo(nodeElement, id, schema));
                    break;

                case "OperationBatch":
                    parsedNodes.Add(ParseOperationBatchNodeInfo(nodeElement, id, schema));
                    break;

                case "ApolloOperation":
                case "ApolloOperationBatch":
                    parsedNodes.Add(ParseApolloOperationNodeInfo(nodeElement, id, schema));
                    break;

                case "EventStream":
                    parsedNodes.Add(ParseEventStreamNodeInfo(nodeElement, id, schema));
                    break;

                case "Introspection":
                    parsedNodes.Add(ParseIntrospectionNodeInfo(nodeElement, id, operation));
                    break;

                case "Node":
                    parsedNodes.Add(ParseNodeFieldNodeInfo(nodeElement, id, operation));
                    break;

                default:
#if NITRO
                    ExecutionNode? connectorNode = null;
                    TryParseConnectorNode(nodeType, nodeElement, id, operation, schema, ref connectorNode);

                    if (connectorNode is not null)
                    {
                        var dependencies = TryParseDependencies(nodeElement, out var parentDependencies);

                        if (parentDependencies is not null)
                        {
                            foreach (var parentId in parentDependencies)
                            {
                                connectorNode.AddParentDependency(parentId);
                            }
                        }

                        parsedNodes.Add(new ParsedConnectorNodeInfo(connectorNode)
                        {
                            Id = id,
                            Dependencies = dependencies
                        });
                        break;
                    }
#endif
                    throw new NotSupportedException($"Unsupported node type: {nodeType}");
            }
        }

        // Phase 2: Separate operations that share a batching group identifier
        // from those that stand alone. Operations in the same group will be
        // merged into a single OperationBatchExecutionNode later, so the
        // gateway can send them to the downstream service in one network call.
        var batchGroups = new Dictionary<int, List<ParsedOperationNodeInfo>>();
        var standaloneNodes = new List<ParsedNodeInfo>();

        foreach (var parsed in parsedNodes)
        {
            if (parsed is ParsedOperationNodeInfo opInfo && opInfo.BatchingGroupId.HasValue)
            {
                if (!batchGroups.TryGetValue(opInfo.BatchingGroupId.Value, out var group))
                {
                    group = [];
                    batchGroups[opInfo.BatchingGroupId.Value] = group;
                }

                group.Add(opInfo);
            }
            else
            {
                standaloneNodes.Add(parsed);
            }
        }

        // Phase 3: Turn the intermediate objects into real execution nodes.
        // We also build a lookup from node identifier to execution node so that
        // Phase 4 can wire up dependencies efficiently.
        var allNodes = new List<(ExecutionNode Node, int[]? Dependencies, Dictionary<string, int>? Branches, int? Fallback)>();
        var nodeMap = new Dictionary<int, ExecutionNode>();

        // Merge each batch group into a single batch execution node.
        // The group identifier becomes the node identifier, and every member
        // operation becomes an entry in the batch node's operation list.
        foreach (var (groupId, groupMembers) in batchGroups)
        {
            var operations = new List<OperationDefinition>();
            var allDeps = new HashSet<int>();

            foreach (var member in groupMembers)
            {
                operations.Add(member.ToOperationDefinition());

                if (member.Dependencies is not null)
                {
                    foreach (var dep in member.Dependencies)
                    {
                        allDeps.Add(dep);
                    }
                }
            }

            // Apollo entity lookups group into their own batch node type because
            // each member operation is sent as its own _entities request.
            ExecutionNode batchNode;

            if (groupMembers[0] is ParsedApolloOperationNodeInfo)
            {
                var operationDefinitions = operations.ToArray();
                var lookups = new ApolloEntityLookup[groupMembers.Count];

                for (var i = 0; i < groupMembers.Count; i++)
                {
                    lookups[i] = ((ParsedApolloOperationNodeInfo)groupMembers[i]).CreateLookup();
                }

                batchNode = ApolloOperationBatchExecutionNode.CreateFromParser(
                    groupId,
                    operationDefinitions,
                    lookups,
                    _operationCompiler.Schema);
            }
            else
            {
                batchNode = new OperationBatchExecutionNode(groupId, operations.ToArray());
            }

            allNodes.Add((batchNode, allDeps.Count > 0 ? allDeps.ToArray() : null, null, null));
            nodeMap[groupId] = batchNode;
        }

        // Convert every node that does not belong to a batch group into its
        // own execution node (for example, a single-operation node or an
        // introspection node).
        foreach (var parsed in standaloneNodes)
        {
            var (node, deps, branches, fallback) = parsed.ToExecutionNodeTuple();
            allNodes.Add((node, deps, branches, fallback));
            nodeMap[node.Id] = node;
        }

        // When multiple operations are merged into one batch node, only the
        // group identifier survives as a real node identifier. Other code may
        // still reference the original member identifiers in dependency lists,
        // so we build a redirect map that translates each absorbed member
        // identifier to the batch node's group identifier.
        var idRedirects = new Dictionary<int, int>();

        foreach (var (groupId, groupMembers) in batchGroups)
        {
            foreach (var member in groupMembers)
            {
                if (member.Id != groupId)
                {
                    idRedirects[member.Id] = groupId;
                }
            }
        }

        // Phase 4: Connect every node to the nodes it depends on. We use the
        // redirect map from above so that a dependency on a merged member
        // identifier correctly resolves to the batch node that now contains it.
        foreach (var (node, dependencies, branches, fallback) in allNodes)
        {
            if (dependencies is not null)
            {
                // Multiple member identifiers can redirect to the same batch
                // node, so dependencies are deduplicated after redirection.
                var seenDependencyIds = new HashSet<int>();

                foreach (var rawDepId in dependencies)
                {
                    var dependencyId = idRedirects.TryGetValue(rawDepId, out var redirectId)
                        ? redirectId
                        : rawDepId;

                    if (!seenDependencyIds.Add(dependencyId))
                    {
                        continue;
                    }

                    if (nodeMap.TryGetValue(dependencyId, out var dependencyNode))
                    {
                        // Operations inside a batch track their own dependencies,
                        // so batch nodes with multiple operations or a single
                        // merged multi-target operation take optional dependencies.
                        // Single-target operation nodes require strict dependencies.
                        if (node is OperationBatchExecutionNode batchNode
                            && (batchNode.Operations.Length > 1
                                || batchNode.Operations[0] is BatchOperationDefinition))
                        {
                            node.AddOptionalDependency(dependencyNode);
                        }
                        else if (node is ApolloOperationBatchExecutionNode apolloBatchNode
                            && (apolloBatchNode.Operations.Length > 1
                                || apolloBatchNode.Operations[0] is BatchOperationDefinition))
                        {
                            node.AddOptionalDependency(dependencyNode);
                        }
                        else if (OperationPlanner.IsEntityReuseOrderingDependency(node, dependencyNode))
                        {
                            node.AddOptionalDependency(dependencyNode);
                        }
                        else
                        {
                            node.AddDependency(dependencyNode);
                        }

                        dependencyNode.AddDependent(node);
                    }
                    else
                    {
                        throw new InvalidOperationException(
                            $"Dependency node with ID {dependencyId} not found for node {node.Id}.");
                    }
                }
            }

            if (node is NodeFieldExecutionNode nodeExecutionNode)
            {
                if (branches is not null)
                {
                    foreach (var (typeName, rawNodeId) in branches)
                    {
                        var nodeId = idRedirects.TryGetValue(rawNodeId, out var rId) ? rId : rawNodeId;

                        if (nodeMap.TryGetValue(nodeId, out var branchNode))
                        {
                            nodeExecutionNode.AddBranch(typeName, branchNode);
                        }
                        else
                        {
                            throw new InvalidOperationException(
                                $"Branch node with ID {nodeId} not found for node {node.Id}.");
                        }
                    }
                }

                if (fallback.HasValue)
                {
                    if (nodeMap.TryGetValue(fallback.Value, out var fallbackNode))
                    {
                        nodeExecutionNode.AddFallbackQuery(fallbackNode);
                    }
                    else
                    {
                        throw new InvalidOperationException(
                            $"Fallback node with ID {fallback} not found for node {node.Id}.");
                    }
                }
            }
        }

        // Build a unified lookup that maps every plan-level identifier to its
        // node. This includes execution nodes *and* the individual operation
        // definitions inside batch nodes. We need both because a member
        // operation's dependency list uses the original identifiers, which may
        // point to another operation definition rather than a top-level node.
        var planNodeMap = new Dictionary<int, IOperationPlanNode>(nodeMap.Count);

        foreach (var (id, node) in nodeMap)
        {
            planNodeMap[id] = node;

            if (node is OperationBatchExecutionNode bn)
            {
                foreach (var op in bn.Operations)
                {
                    planNodeMap[op.Id] = op;
                }
            }

            if (node is ApolloOperationBatchExecutionNode abn)
            {
                foreach (var op in abn.Operations)
                {
                    planNodeMap[op.Id] = op;
                }
            }
        }

        var apolloDefinitions = OperationPlanner.IndexApolloDefinitions(nodeMap.Values);

        // Each operation definition inside a batch node tracks its own
        // dependencies so the executor can skip individual operations whose
        // prerequisites were not met. Here we resolve those per-operation
        // dependencies using the original identifiers from the JSON.
        foreach (var (groupId, groupMembers) in batchGroups)
        {
            if (!nodeMap.TryGetValue(groupId, out var groupNode))
            {
                continue;
            }

            var memberIndex = 0;

            foreach (var member in groupMembers)
            {
                if (member.Dependencies is { Length: > 0 })
                {
                    var opDef = groupNode switch
                    {
                        OperationBatchExecutionNode batch => batch.Operations[memberIndex],
                        ApolloOperationBatchExecutionNode apolloBatch => apolloBatch.Operations[memberIndex],
                        _ => null
                    };

                    if (opDef is not null)
                    {
                        foreach (var depId in member.Dependencies)
                        {
                            if (planNodeMap.TryGetValue(depId, out var depNode))
                            {
                                if ((groupNode is OperationBatchExecutionNode
                                        && OperationPlanner.IsEntityReuseOrderingDependency(opDef, depNode))
                                    || (groupNode is ApolloOperationBatchExecutionNode apolloGroup
                                        && OperationPlanner.IsEntityReuseOrderingDependency(
                                            apolloGroup,
                                            memberIndex,
                                            depNode,
                                            apolloDefinitions)))
                                {
                                    opDef.AddOptionalDependency(depNode);
                                }
                                else
                                {
                                    opDef.AddDependency(depNode);
                                }
                            }
                        }
                    }
                }

                memberIndex++;
            }
        }

        // Seal every node so its dependency and dependent lists become
        // immutable. After this point no further wiring changes are allowed.
        foreach (var (node, _, _, _) in allNodes)
        {
            node.Seal();
        }

        return [.. nodeMap.Values.OrderBy(t => t.Id)];
    }

    private static ParsedOperationNodeInfo ParseOperationNodeInfo(
        JsonElement nodeElement, int id, FusionSchemaDefinition schema)
    {
        var (schemaName, opSource, lookupTypeName, source, requirements, forwardedVariables,
            resultSelectionSet, dependencies, parentDependencies, batchingGroupId,
            conditions, conditionAlternatives, requiresFileUpload) = ParseCommonOperationFields(nodeElement);

        SelectionPath? target = null;

        if (nodeElement.TryGetProperty("target", out var targetElement))
        {
            target = SelectionPath.Parse(targetElement.GetString()!);
        }

        var parentType = ResolveResultSelectionSetType(schema, opSource.Type, source ?? SelectionPath.Root);

        return new ParsedSingleOperationNodeInfo
        {
            Id = id,
            SchemaName = schemaName,
            OperationSource = opSource,
            LookupTypeName = lookupTypeName,
            Source = source ?? SelectionPath.Root,
            Target = target ?? SelectionPath.Root,
            Requirements = requirements?.ToArray() ?? [],
            ForwardedVariables = forwardedVariables ?? [],
            ResultSelectionSet =
                ResultSelectionSet.CreateFromPlan(
                    resultSelectionSet!,
                    schema,
                    parentType,
                    schemaName),
            Dependencies = dependencies,
            ParentDependencies = parentDependencies,
            BatchingGroupId = batchingGroupId,
            Conditions = conditions,
            ConditionAlternatives = conditionAlternatives,
            RequiresFileUpload = requiresFileUpload,
            Schema = schema
        };
    }

    private static ParsedApolloOperationNodeInfo ParseApolloOperationNodeInfo(
        JsonElement nodeElement, int id, FusionSchemaDefinition schema)
    {
        var (schemaName, opSource, _, source, requirements, forwardedVariables,
            resultSelectionSet, dependencies, parentDependencies, batchingGroupId,
            conditions, conditionAlternatives, requiresFileUpload) = ParseCommonOperationFields(nodeElement);

        if (string.IsNullOrEmpty(schemaName))
        {
            throw new InvalidOperationException(
                "The schema is required on an Apollo operation of a valid operation plan.");
        }

        SelectionPath? target = null;

        if (nodeElement.TryGetProperty("target", out var targetElement))
        {
            target = SelectionPath.Parse(targetElement.GetString()!);
        }

        SelectionPath[]? targets = null;

        if (nodeElement.TryGetProperty("targets", out var targetsElement))
        {
            targets = targetsElement.EnumerateArray().Select(e => SelectionPath.Parse(e.GetString()!)).ToArray();
        }

        var entityTypeName = ParseApolloEntityType(nodeElement);
        var parentType = ResolveResultSelectionSetType(schema, opSource.Type, source ?? SelectionPath.Root);

        return new ParsedApolloOperationNodeInfo
        {
            Id = id,
            SchemaName = schemaName,
            OperationSource = opSource,
            Source = source ?? SelectionPath.Root,
            Target = target ?? SelectionPath.Root,
            Targets = targets,
            Requirements = requirements?.ToArray() ?? [],
            ForwardedVariables = forwardedVariables ?? [],
            ResultSelectionSet =
                ResultSelectionSet.CreateFromPlan(
                    resultSelectionSet!,
                    schema,
                    parentType,
                    schemaName),
            Dependencies = dependencies,
            ParentDependencies = parentDependencies,
            BatchingGroupId = batchingGroupId,
            Conditions = conditions,
            ConditionAlternatives = conditionAlternatives,
            RequiresFileUpload = requiresFileUpload,
            Schema = schema,
            FusionSchema = schema,
            EntityTypeName = entityTypeName
        };
    }

    private static string ParseApolloEntityType(JsonElement nodeElement)
    {
        if (!nodeElement.TryGetProperty("entityType", out var entityTypeElement)
            || entityTypeElement.GetString() is not { Length: > 0 } entityTypeName)
        {
            throw new InvalidOperationException(
                "The entityType is required on an Apollo operation of a valid operation plan.");
        }

        return entityTypeName;
    }

    private static ParsedEventStreamNodeInfo ParseEventStreamNodeInfo(
        JsonElement nodeElement, int id, ISchemaDefinition schema)
    {
        var resultSelectionSet = Utf8GraphQLParser.Syntax.ParseSelectionSet(
            nodeElement.GetProperty("resultSelectionSet").GetString()!);
        var source = nodeElement.TryGetProperty("source", out var sourceElement)
            ? SelectionPath.Parse(sourceElement.GetString()!)
            : SelectionPath.Root;
        var target = nodeElement.TryGetProperty("target", out var targetElement)
            ? SelectionPath.Parse(targetElement.GetString()!)
            : SelectionPath.Root;
        var dependencies = TryParseDependencies(nodeElement, out var parentDependencies);
        var conditions = TryParseConditions(nodeElement);
        var fieldName = nodeElement.GetProperty("fieldName").GetString()!;
        var message = nodeElement.GetProperty("eventStream").GetProperty("message").GetString()!;
        var eventStreamSource = ParseEventStreamSource(nodeElement, fieldName, message);

        return new ParsedEventStreamNodeInfo
        {
            Id = id,
            FieldName = fieldName,
            Source = source,
            Target = target,
            ResultSelectionSet = ResultSelectionSet.CreateFromPlan(resultSelectionSet, schema),
            EventStreamSource = eventStreamSource,
            Message = message,
            Dependencies = dependencies,
            ParentDependencies = parentDependencies,
            Conditions = conditions
        };
    }

    private static EventStreamSource ParseEventStreamSource(
        JsonElement nodeElement,
        string fieldName,
        string message)
    {
        var eventStreamElement = nodeElement.GetProperty("eventStream");
        var topics = ParseTopics(eventStreamElement, fieldName);
        var broker = eventStreamElement.TryGetProperty("broker", out var brokerElement)
            ? brokerElement.GetString()
            : null;
        var cursorField = eventStreamElement.TryGetProperty("cursorField", out var cursorFieldElement)
            ? cursorFieldElement.GetString()
            : null;
        var cursorArgument = eventStreamElement.TryGetProperty("cursorArgument", out var cursorArgumentElement)
            ? cursorArgumentElement.GetString()
            : null;

        return new EventStreamSource
        {
            SchemaName = eventStreamElement.GetProperty("schema").GetString()!,
            FieldName = fieldName,
            Topics = topics,
            Broker = broker,
            Message = FieldDirectiveParser.ParseSelectionSet(message),
            CursorField = cursorField,
            CursorArgument = cursorArgument
        };
    }

    private static ImmutableArray<string> ParseTopics(JsonElement eventStreamElement, string fieldName)
    {
        if (!eventStreamElement.TryGetProperty("topics", out var topicsElement))
        {
            return [fieldName];
        }

        var builder = ImmutableArray.CreateBuilder<string>();

        foreach (var topicElement in topicsElement.EnumerateArray())
        {
            if (topicElement.GetString() is { } topic)
            {
                builder.Add(topic);
            }
        }

        return builder.Count == 0
            ? [fieldName]
            : builder.ToImmutable();
    }

    private static ParsedOperationNodeInfo ParseOperationBatchNodeInfo(
        JsonElement nodeElement, int id, FusionSchemaDefinition schema)
    {
        var (schemaName, opSource, lookupTypeName, source, requirements, forwardedVariables,
            resultSelectionSet, dependencies, parentDependencies, batchingGroupId,
            conditions, conditionAlternatives, requiresFileUpload) = ParseCommonOperationFields(nodeElement);

        var targets = nodeElement.TryGetProperty("targets", out var targetsElement)
            ? targetsElement.EnumerateArray().Select(e => SelectionPath.Parse(e.GetString()!)).ToArray()
            : [];

        var parentType = ResolveResultSelectionSetType(schema, opSource.Type, source ?? SelectionPath.Root);

        return new ParsedBatchOperationNodeInfo
        {
            Id = id,
            SchemaName = schemaName,
            OperationSource = opSource,
            LookupTypeName = lookupTypeName,
            Source = source ?? SelectionPath.Root,
            Targets = targets,
            Requirements = requirements?.ToArray() ?? [],
            ForwardedVariables = forwardedVariables ?? [],
            ResultSelectionSet =
                ResultSelectionSet.CreateFromPlan(
                    resultSelectionSet!,
                    schema,
                    parentType,
                    schemaName),
            Dependencies = dependencies,
            ParentDependencies = parentDependencies,
            BatchingGroupId = batchingGroupId,
            Conditions = conditions,
            ConditionAlternatives = conditionAlternatives,
            RequiresFileUpload = requiresFileUpload,
            Schema = schema
        };
    }

    // Reconstructs the type that declares a fetch node's result selection set by walking the
    // source path from the operation root type, mirroring how BuildExecutionTree passes
    // operationStep.Type into ResultSelectionSet.Create. This is what lets a rehydrated plan
    // re-derive @interfaceObject opacity, so a cached plan behaves like a freshly built one.
    private static ITypeDefinition? ResolveResultSelectionSetType(
        FusionSchemaDefinition schema,
        OperationType operationType,
        SelectionPath source)
    {
        ITypeDefinition current = schema.GetOperationType(operationType);

        for (var i = 0; i < source.Length; i++)
        {
            var segment = source[i];

            switch (segment.Kind)
            {
                case SelectionPathSegmentKind.Field:
                    if (current is not IComplexTypeDefinition complexType
                        || !complexType.Fields.TryGetField(segment.Name, out var field))
                    {
                        return null;
                    }

                    current = field.Type.NamedType();
                    break;

                case SelectionPathSegmentKind.InlineFragment:
                    if (!schema.Types.TryGetType(segment.Name, out var fragmentType))
                    {
                        return null;
                    }

                    current = fragmentType;
                    break;
            }
        }

        return current;
    }

    private static (string? schemaName, OperationSourceText opSource, string? lookupTypeName,
        SelectionPath? source, List<OperationRequirement>? requirements, string[]? forwardedVariables,
        SelectionSetNode? resultSelectionSet, int[]? dependencies, int[]? parentDependencies,
        int? batchingGroupId, ExecutionNodeCondition[] conditions,
        ExecutionNodeCondition[][] conditionAlternatives, bool requiresFileUpload)
        ParseCommonOperationFields(JsonElement nodeElement)
    {
        string? schemaName = null;

        if (nodeElement.TryGetProperty("schema", out var schemaElement))
        {
            schemaName = schemaElement.GetString()!;
        }

        var operationElement = nodeElement.GetProperty("operation");
        var operationName = operationElement.GetProperty("name").GetString()!;
        var operationType = Enum.Parse<OperationType>(operationElement.GetProperty("kind").GetString()!);
        // The parsed document string is transient: encode it to UTF-8 once and discard it.
        var document = operationElement.GetProperty("document").GetString()!;
        var documentBytes = Encoding.UTF8.GetBytes(document);
        var sha256 = operationElement.GetProperty("hash").GetString()!;
        var hash = OperationSourceTextHash.From(
            sha256,
            operationElement.GetProperty("xxHash").GetUInt64());

        var lookupTypeName = nodeElement.TryGetProperty("lookupTypeName", out var lookupTypeNameElement)
            ? lookupTypeNameElement.GetString()
            : null;

        SelectionPath? source = null;
        List<OperationRequirement>? requirements = null;
        string[]? forwardedVariables = null;
        SelectionSetNode? resultSelectionSet = null;
        int[]? dependencies = null;
        int? batchingGroupId = null;

        if (nodeElement.TryGetProperty("source", out var sourceElement))
        {
            source = SelectionPath.Parse(sourceElement.GetString()!);
        }

        var opSource = new OperationSourceText(
            operationName,
            operationType,
            documentBytes,
            hash);

        if (nodeElement.TryGetProperty("requirements", out var requirementsElement))
        {
            requirements = [];

            foreach (var requirementElement in requirementsElement.EnumerateArray())
            {
                var requirementName = requirementElement.GetProperty("name").GetString()!;
                var requirementType = requirementElement.GetProperty("type").GetString()!;
                var requirementPath = requirementElement.GetProperty("path").GetString()!;
                var internalAlias =
                    requirementElement.TryGetProperty("internalAlias", out var internalAliasElement)
                        ? internalAliasElement.GetString()
                        : null;
                var selectionMap = requirementElement.GetProperty("selectionMap").GetString()!;
                var requirementTypeNode = Utf8GraphQLParser.Syntax.ParseTypeReference(requirementType);

                requirements.Add(new OperationRequirement(
                    requirementName,
                    requirementTypeNode,
                    SelectionPath.Parse(requirementPath),
                    FieldSelectionMapParser.Parse(selectionMap),
                    ParseContextRoots(requirementElement),
                    internalAlias));
            }
        }

        if (nodeElement.TryGetProperty("forwardedVariables", out var forwardedVariablesElement))
        {
            forwardedVariables = forwardedVariablesElement
                .EnumerateArray()
                .Select(e => e.GetString()!)
                .ToArray();
        }

        if (nodeElement.TryGetProperty("resultSelectionSet", out var resultSelectionSetElement)
            && resultSelectionSetElement.GetString() is { Length: > 0 } resultSelectionSetSyntax)
        {
            resultSelectionSet = Utf8GraphQLParser.Syntax.ParseSelectionSet(resultSelectionSetSyntax);
        }

        if (resultSelectionSet is null)
        {
            throw new InvalidOperationException("The resultSelectionSet is required in a valid operation plan.");
        }

        dependencies = TryParseDependencies(nodeElement, out var parentDependencies);

        if (nodeElement.TryGetProperty("batchingGroupId", out var batchingGroupIdElement))
        {
            batchingGroupId = batchingGroupIdElement.GetInt32();
        }

        var conditions = TryParseConditions(nodeElement);
        var conditionAlternatives = TryParseConditionAlternatives(nodeElement);

        var requiresFileUpload = nodeElement.TryGetProperty("requiresFileUpload", out var requiresFileUploadElement)
            && requiresFileUploadElement.ValueKind == JsonValueKind.True;

        return (schemaName, opSource, lookupTypeName, source, requirements, forwardedVariables,
            resultSelectionSet, dependencies, parentDependencies, batchingGroupId, conditions,
            conditionAlternatives, requiresFileUpload);
    }

    private static int[]? TryParseDependencies(
        JsonElement nodeElement,
        out int[]? parentDependencies)
    {
        parentDependencies = null;

        if (nodeElement.TryGetProperty("dependencies", out var dependenciesElement))
        {
            List<int>? intDeps = null;
            List<int>? parentDeps = null;

            foreach (var dependencyElement in dependenciesElement.EnumerateArray())
            {
                switch (dependencyElement.ValueKind)
                {
                    case JsonValueKind.Number:
                        intDeps ??= [];
                        intDeps.Add(dependencyElement.GetInt32());
                        break;

                    case JsonValueKind.Object:
                        parentDeps ??= [];
                        parentDeps.Add(dependencyElement.GetProperty("parentNodeId").GetInt32());
                        break;

                    default:
                        throw new InvalidOperationException(
                            $"Unsupported dependency element kind: {dependencyElement.ValueKind}.");
                }
            }

            parentDependencies = parentDeps?.ToArray();
            return intDeps?.ToArray();
        }

        return null;
    }

    private static ParsedIntrospectionNodeInfo ParseIntrospectionNodeInfo(
        JsonElement nodeElement,
        int id,
        Operation operation)
    {
        var selectionsElement = nodeElement.GetProperty("selections");
        var selections = new List<Selection>();

        foreach (var selectionElement in selectionsElement.EnumerateArray())
        {
            var responseName = selectionElement.GetProperty("responseName").GetString()!;
            var selection = GetRootSelection(responseName);
            selections.Add(selection);
        }

        var conditions = TryParseConditions(nodeElement);

        return new ParsedIntrospectionNodeInfo
        {
            Id = id,
            Selections = selections.ToArray(),
            Conditions = conditions
        };

        Selection GetRootSelection(string responseName)
        {
            foreach (var selection in operation.RootSelectionSet.Selections)
            {
                if (selection.ResponseName.Equals(responseName, StringComparison.Ordinal))
                {
                    return selection;
                }
            }

            throw new InvalidOperationException(
                $"Root selection with response name '{responseName}' not found in operation '{operation.Id}'.");
        }
    }

    private static ParsedNodeFieldNodeInfo ParseNodeFieldNodeInfo(
        JsonElement nodeElement, int id, Operation operation)
    {
        var responseName = nodeElement.GetProperty("responseName").GetString()!;

        var idValueProperty = nodeElement.GetProperty("idValue").GetString()!;
        var idValue = Utf8GraphQLParser.Syntax.ParseValueLiteral(idValueProperty, false);

        if (idValue is VariableNode variableNode)
        {
            if (!operation.Definition.VariableDefinitions
                .Any(v => v.Variable.Equals(variableNode, SyntaxComparison.Syntax)))
            {
                throw new InvalidOperationException(
                    $"'idValue' references non-existent '{variableNode.Name}' variable.");
            }
        }
        else if (idValue is not StringValueNode)
        {
            throw new InvalidOperationException(
                $"Expected 'idValue' to be a {nameof(VariableNode)} or {nameof(StringValueNode)}.");
        }

        var branchesElement = nodeElement.GetProperty("branches");
        var branches = new Dictionary<string, int>();

        foreach (var branch in branchesElement.EnumerateObject())
        {
            var nodeId = branch.Value.GetInt32();

            branches.Add(branch.Name, nodeId);
        }

        var fallbackNodeId = nodeElement.GetProperty("fallback").GetInt32();

        var conditions = TryParseConditions(nodeElement);

        return new ParsedNodeFieldNodeInfo
        {
            Id = id,
            ResponseName = responseName,
            IdValue = idValue,
            Conditions = conditions,
            Branches = branches,
            FallbackNodeId = fallbackNodeId
        };
    }

    private static ExecutionNodeCondition[] TryParseConditions(JsonElement nodeElement)
    {
        if (!nodeElement.TryGetProperty("conditions", out var conditionsElement))
        {
            return [];
        }

        return ParseConditionArray(conditionsElement);
    }

    private static ExecutionNodeCondition[][] TryParseConditionAlternatives(JsonElement nodeElement)
    {
        if (!nodeElement.TryGetProperty("conditionAlternatives", out var alternativesElement))
        {
            return [];
        }

        var alternatives = new List<ExecutionNodeCondition[]>();

        foreach (var alternativeElement in alternativesElement.EnumerateArray())
        {
            alternatives.Add(ParseConditionArray(alternativeElement));
        }

        return alternatives.ToArray();
    }

    private static ExecutionNodeCondition[] ParseConditionArray(JsonElement conditionsElement)
    {
        var conditions = new List<ExecutionNodeCondition>();

        foreach (var conditionElement in conditionsElement.EnumerateArray())
        {
            conditions.Add(new ExecutionNodeCondition
            {
                VariableName = conditionElement.GetProperty("variable").GetString()!.TrimStart('$'),
                PassingValue = conditionElement.GetProperty("passingValue").GetBoolean()
            });
        }

        return conditions.ToArray();
    }

    // The classes below are lightweight intermediate representations used only
    // during parsing. They hold the raw values extracted from JSON so we can
    // first group and redirect identifiers before creating the final execution
    // nodes and wiring their dependencies.

    private abstract class ParsedNodeInfo
    {
        public int Id { get; init; }
        public int[]? Dependencies { get; init; }

        public abstract (ExecutionNode Node, int[]? Dependencies, Dictionary<string, int>? Branches, int? Fallback)
            ToExecutionNodeTuple();
    }

#if NITRO
    private sealed class ParsedConnectorNodeInfo(ExecutionNode node) : ParsedNodeInfo
    {
        public override (ExecutionNode, int[]?, Dictionary<string, int>?, int?) ToExecutionNodeTuple()
            => (node, Dependencies, null, null);
    }
#endif

    private abstract class ParsedOperationNodeInfo : ParsedNodeInfo
    {
        public string? SchemaName { get; init; }
        public required OperationSourceText OperationSource { get; init; }
        public string? LookupTypeName { get; init; }
        public required SelectionPath Source { get; init; }
        public OperationRequirement[] Requirements { get; init; } = [];
        public string[] ForwardedVariables { get; init; } = [];
        public required ResultSelectionSet ResultSelectionSet { get; init; }
        public int? BatchingGroupId { get; init; }
        public int[]? ParentDependencies { get; init; }
        public ExecutionNodeCondition[] Conditions { get; init; } = [];
        public ExecutionNodeCondition[][] ConditionAlternatives { get; init; } = [];
        public bool RequiresFileUpload { get; init; }
        public required ISchemaDefinition Schema { get; init; }

        public abstract OperationDefinition ToOperationDefinition();
    }

    private sealed class ParsedSingleOperationNodeInfo : ParsedOperationNodeInfo
    {
        public required SelectionPath Target { get; init; }

        public override OperationDefinition ToOperationDefinition()
        {
            var definition = new SingleOperationDefinition(
                Id,
                OperationSource,
                LookupTypeName,
                SchemaName,
                Target,
                Source,
                Requirements,
                ForwardedVariables,
                ResultSelectionSet,
                Conditions,
                ConditionAlternatives,
                RequiresFileUpload);

            if (ParentDependencies is not null)
            {
                foreach (var parentId in ParentDependencies)
                {
                    definition.AddParentDependency(parentId);
                }
            }

            return definition;
        }

        public override (ExecutionNode, int[]?, Dictionary<string, int>?, int?) ToExecutionNodeTuple()
        {
            var node = new OperationExecutionNode(
                Id,
                OperationSource,
                LookupTypeName,
                SchemaName,
                Target,
                Source,
                Requirements,
                ForwardedVariables,
                ResultSelectionSet,
                Conditions,
                ConditionAlternatives,
                RequiresFileUpload);

            if (ParentDependencies is not null)
            {
                foreach (var parentId in ParentDependencies)
                {
                    node.AddParentDependency(parentId);
                }
            }

            return (node, Dependencies, null, null);
        }
    }

    private sealed class ParsedApolloOperationNodeInfo : ParsedOperationNodeInfo
    {
        public required SelectionPath Target { get; init; }

        public SelectionPath[]? Targets { get; init; }

        public required FusionSchemaDefinition FusionSchema { get; init; }

        public required string EntityTypeName { get; init; }

        public ApolloEntityLookup CreateLookup()
            => new(
                OperationSource,
                Utf8GraphQLOperationParser.Parse(OperationSource.Value, ParserOptions.Trusted),
                EntityTypeName,
                LookupEntityQueryRewriter.GetRepresentationsVariableName(OperationSource),
                RepresentationShape: default);

        public override OperationDefinition ToOperationDefinition()
        {
            OperationDefinition definition = Targets is null
                ? new SingleOperationDefinition(
                    Id,
                    OperationSource,
                    lookupTypeName: null,
                    SchemaName,
                    Target,
                    Source,
                    Requirements,
                    ForwardedVariables,
                    ResultSelectionSet,
                    Conditions,
                    ConditionAlternatives,
                    RequiresFileUpload)
                : new BatchOperationDefinition(
                    Id,
                    OperationSource,
                    lookupTypeName: null,
                    SchemaName,
                    Targets,
                    Source,
                    Requirements,
                    ForwardedVariables,
                    ResultSelectionSet,
                    Conditions,
                    ConditionAlternatives,
                    RequiresFileUpload);

            if (ParentDependencies is not null)
            {
                foreach (var parentId in ParentDependencies)
                {
                    definition.AddParentDependency(parentId);
                }
            }

            return definition;
        }

        public override (ExecutionNode, int[]?, Dictionary<string, int>?, int?) ToExecutionNodeTuple()
        {
            var node = ApolloOperationExecutionNode.CreateFromParser(
                Id,
                OperationSource,
                EntityTypeName,
                SchemaName!,
                Target,
                Requirements,
                ForwardedVariables,
                ResultSelectionSet,
                Conditions,
                ConditionAlternatives,
                RequiresFileUpload,
                FusionSchema);

            if (ParentDependencies is not null)
            {
                foreach (var parentId in ParentDependencies)
                {
                    node.AddParentDependency(parentId);
                }
            }

            return (node, Dependencies, null, null);
        }
    }

    private sealed class ParsedEventStreamNodeInfo : ParsedNodeInfo
    {
        public required string FieldName { get; init; }

        public required SelectionPath Source { get; init; }

        public required SelectionPath Target { get; init; }

        public required ResultSelectionSet ResultSelectionSet { get; init; }

        public required EventStreamSource EventStreamSource { get; init; }

        public required string Message { get; init; }

        public int[]? ParentDependencies { get; init; }

        public ExecutionNodeCondition[] Conditions { get; init; } = [];

        public override (ExecutionNode, int[]?, Dictionary<string, int>?, int?) ToExecutionNodeTuple()
        {
            var node = new EventStreamExecutionNode(
                Id,
                FieldName,
                Target,
                Source,
                ResultSelectionSet,
                EventStreamSource,
                Message,
                Conditions);

            if (ParentDependencies is not null)
            {
                foreach (var parentId in ParentDependencies)
                {
                    node.AddParentDependency(parentId);
                }
            }

            return (node, Dependencies, null, null);
        }
    }

    private sealed class ParsedBatchOperationNodeInfo : ParsedOperationNodeInfo
    {
        public SelectionPath[] Targets { get; init; } = [];

        public override OperationDefinition ToOperationDefinition()
        {
            var definition = new BatchOperationDefinition(
                Id,
                OperationSource,
                LookupTypeName,
                SchemaName,
                Targets,
                Source,
                Requirements,
                ForwardedVariables,
                ResultSelectionSet,
                Conditions,
                ConditionAlternatives,
                RequiresFileUpload);

            if (ParentDependencies is not null)
            {
                foreach (var parentId in ParentDependencies)
                {
                    definition.AddParentDependency(parentId);
                }
            }

            return definition;
        }

        public override (ExecutionNode, int[]?, Dictionary<string, int>?, int?) ToExecutionNodeTuple()
        {
            // This batch operation does not share a batching group with any other
            // operation, so it stands alone. We still wrap it in an
            // OperationBatchExecutionNode because the executor expects batch
            // operations to run through the batch execution path.
            var opDef = ToOperationDefinition();
            var batchNode = new OperationBatchExecutionNode(Id, [opDef]);

            return (batchNode, Dependencies, null, null);
        }
    }

    private sealed class ParsedIntrospectionNodeInfo : ParsedNodeInfo
    {
        public Selection[] Selections { get; init; } = [];
        public ExecutionNodeCondition[] Conditions { get; init; } = [];

        public override (ExecutionNode, int[]?, Dictionary<string, int>?, int?) ToExecutionNodeTuple()
        {
            var node = new IntrospectionExecutionNode(Id, Selections, Conditions);

            return (node, Dependencies, null, null);
        }
    }

    private sealed class ParsedNodeFieldNodeInfo : ParsedNodeInfo
    {
        public string ResponseName { get; init; } = "";
        public IValueNode IdValue { get; init; } = null!;
        public ExecutionNodeCondition[] Conditions { get; init; } = [];
        public Dictionary<string, int>? Branches { get; init; }
        public int FallbackNodeId { get; init; }

        public override (ExecutionNode, int[]?, Dictionary<string, int>?, int?) ToExecutionNodeTuple()
        {
            var node = new NodeFieldExecutionNode(Id, ResponseName, IdValue, Conditions);

            return (node, Dependencies, Branches, FallbackNodeId);
        }
    }
}
