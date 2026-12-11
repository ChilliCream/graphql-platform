using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Results;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Language;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion.Execution;

internal static partial class OperationPlanExecutor
{
    public static async Task<IExecutionResult> ExecuteAsync(
        RequestContext requestContext,
        IVariableValueCollection variables,
        int variableIndex,
        PolicyEvaluationResult policyResult,
        OperationPlan operationPlan,
        CancellationToken cancellationToken)
    {
        await using var context = requestContext.Schema.Services.GetRequiredService<OperationPlanContextPool>().Rent();

        // We reuse a pooled CancellationTokenSource that can halt the execution engine without
        // cancelling the entire request pipeline. The request token is linked in so that
        // client-abort / server-shutdown still propagates.
        var (executionCts, cancellationRegistration) = context.RentEngineCancellation(cancellationToken);

        try
        {
            context.Initialize(
                requestContext,
                variables,
                variableIndex,
                policyResult,
                operationPlan,
                executionCts);

            // The engine token is linked to the request token, so it shares the request deadline.
            context.HasExecutionDeadline =
                requestContext.Features.Get<ExecutionDeadline>()?.Covers(cancellationToken) is true;

            context.Begin();

            switch (operationPlan.Operation.Definition.Operation)
            {
                case OperationType.Query:
                    await ExecuteQueryAsync(context, operationPlan, executionCts.Token);
                    break;

                case OperationType.Mutation:
                    await ExecuteMutationAsync(context, operationPlan, executionCts.Token);
                    break;

                default:
                    throw new InvalidOperationException("Only queries and mutations can be executed.");
            }

            // If the original CancellationToken of the request was cancelled,
            // the Execution nodes and the PlanExecutor should have been gracefully cancelled,
            // so we throw here to properly cancel the request execution.
            cancellationToken.ThrowIfCancellationRequested();

            return context.Complete();
        }
        catch (NullConditionVariableException)
        {
            return await ExecuteWithNullConditionVariablesAsync(
                context,
                requestContext,
                variables,
                variableIndex,
                policyResult,
                operationPlan,
                executionCts,
                cancellationToken);
        }
        finally
        {
            // Dispose the parent-token registration BEFORE returning the source for reuse so a
            // stale registration can never fire into a reset source. DisposeAsync waits for an
            // in-flight cancel callback to finish.
            await cancellationRegistration.DisposeAsync();
            context.ReturnEngineCancellation();
        }
    }

    private static async Task<IExecutionResult> ExecuteWithNullConditionVariablesAsync(
        OperationPlanContext context,
        RequestContext requestContext,
        IVariableValueCollection variables,
        int variableIndex,
        PolicyEvaluationResult policyResult,
        OperationPlan operationPlan,
        CancellationTokenSource executionCts,
        CancellationToken cancellationToken)
    {
        var operation = operationPlan.Operation;
        var sanitizedVariables = NullConditionVariableHandler.SanitizeVariables(operation, variables);

        context.Initialize(
            requestContext,
            sanitizedVariables,
            variableIndex,
            policyResult,
            operationPlan,
            executionCts);

        context.HasExecutionDeadline =
            requestContext.Features.Get<ExecutionDeadline>()?.Covers(cancellationToken) is true;

        context.Begin();

        if (!NullConditionVariableHandler.HasRootInvalidCondition(operation, variables))
        {
            switch (operation.Definition.Operation)
            {
                case OperationType.Query:
                    await ExecuteQueryAsync(context, operationPlan, executionCts.Token);
                    break;

                case OperationType.Mutation:
                    await ExecuteMutationAsync(context, operationPlan, executionCts.Token);
                    break;

                default:
                    throw new InvalidOperationException("Only queries and mutations can be executed.");
            }

            cancellationToken.ThrowIfCancellationRequested();
        }

        context.FinalizeInvalidConditions(variables);

        return context.Complete();
    }

    public static async Task<IExecutionResult> ExecuteWithDeferAsync(
        RequestContext requestContext,
        IVariableValueCollection variables,
        PolicyEvaluationResult policyResult,
        OperationPlan operationPlan,
        CancellationToken cancellationToken)
    {
        // Execute the main (non-deferred) plan nodes first.
        var executionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        OperationPlanContext? rootContext = null;

        try
        {
            rootContext = requestContext.Schema.Services.GetRequiredService<OperationPlanContextPool>().Rent();
            rootContext.Initialize(
                requestContext,
                variables,
                variableIndex: -1,
                policyResult,
                operationPlan,
                executionCts);

            rootContext.Begin();

            switch (operationPlan.Operation.Definition.Operation)
            {
                case OperationType.Query:
                    await ExecuteQueryAsync(rootContext, operationPlan, executionCts.Token);
                    break;

                case OperationType.Mutation:
                    await ExecuteMutationAsync(rootContext, operationPlan, executionCts.Token);
                    break;

                default:
                    throw new InvalidOperationException("Only queries and mutations can use @defer.");
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Complete the initial result while retaining data needed by active
            // incremental plans.
            var initialResult = rootContext.Complete(retainMemoryForDefer: true);

            // Compute the active delivery groups (one per @defer occurrence whose
            // @defer(if:) evaluates to true) and the incremental plans that will actually run.
            // The running plans come from the rule the policy evaluator shares.
            rootContext.ActivateIncrementalPlans(operationPlan, variables);
            var activeDeliveryGroups = rootContext.ActiveDeliveryGroups;

            // Mark top-level active delivery groups as pending on the initial
            // result. Nested delivery groups are marked pending after their
            // parent incremental plan completes.
            var pendingResults = ImmutableList.CreateBuilder<PendingResult>();
            foreach (var deliveryGroup in operationPlan.DeliveryGroups)
            {
                if (deliveryGroup.Parent is not null)
                {
                    continue;
                }

                if (!activeDeliveryGroups.IsSet(deliveryGroup.Id))
                {
                    continue;
                }

                pendingResults.Add(new PendingResult(
                    deliveryGroup.Id,
                    operationPlan.GetDeliveryPath(deliveryGroup.Id).PendingPath,
                    deliveryGroup.Label));
            }

            initialResult.HasNext = pendingResults.Count > 0;
            initialResult.Pending = pendingResults.ToImmutable();

            if (pendingResults.Count == 0)
            {
                // No active top-level delivery groups. Transfer retained
                // result resources to the initial result.
                rootContext.TransferRetainedMemoryTo(initialResult);
                executionCts.Dispose();
                await rootContext.DisposeAsync();
                return initialResult;
            }

            // Capture the single request arena now. The request executor detaches it from the
            // request context once this method returns the stream, so every incremental plan reuses
            // the captured arena instead of minting its own, and the stream seals it once when read
            // to completion.
            var stream = new ResponseStream(
                () => CreateIncrementalStream(
                    requestContext,
                    variables,
                    policyResult,
                    operationPlan,
                    initialResult,
                    rootContext,
                    cancellationToken),
                ExecutionResultKind.DeferredResult);

            stream.RegisterForCleanup(rootContext);
            stream.RegisterForCleanup(executionCts);
            return stream;
        }
        catch (NullConditionVariableException)
        {
            return await ExecuteWithDeferAndNullConditionVariablesAsync(
                rootContext!,
                requestContext,
                variables,
                policyResult,
                operationPlan,
                executionCts,
                cancellationToken);
        }
        catch (Exception)
        {
            executionCts.Dispose();

            if (rootContext is not null)
            {
                await rootContext.DisposeAsync();
            }

            throw;
        }
    }

    private static async Task<IExecutionResult> ExecuteWithDeferAndNullConditionVariablesAsync(
        OperationPlanContext rootContext,
        RequestContext requestContext,
        IVariableValueCollection variables,
        PolicyEvaluationResult policyResult,
        OperationPlan operationPlan,
        CancellationTokenSource executionCts,
        CancellationToken cancellationToken)
    {
        try
        {
            var operation = operationPlan.Operation;
            var sanitizedVariables = NullConditionVariableHandler.SanitizeVariables(operation, variables);

            rootContext.Initialize(
                requestContext,
                sanitizedVariables,
                variableIndex: -1,
                policyResult,
                operationPlan,
                executionCts);

            rootContext.Begin();

            if (NullConditionVariableHandler.HasRootInvalidCondition(operation, variables))
            {
                rootContext.FinalizeInvalidConditions(variables);
                var rootFailureResult = rootContext.Complete();
                executionCts.Dispose();
                await rootContext.DisposeAsync();
                return rootFailureResult;
            }

            switch (operation.Definition.Operation)
            {
                case OperationType.Query:
                    await ExecuteQueryAsync(rootContext, operationPlan, executionCts.Token);
                    break;

                case OperationType.Mutation:
                    await ExecuteMutationAsync(rootContext, operationPlan, executionCts.Token);
                    break;

                default:
                    throw new InvalidOperationException("Only queries and mutations can use @defer.");
            }

            cancellationToken.ThrowIfCancellationRequested();

            rootContext.FinalizeInvalidConditions(variables);
            var initialResult = rootContext.Complete(retainMemoryForDefer: true);

            if (initialResult.Data.HasValue && initialResult.Data.Value.IsValueNull)
            {
                rootContext.TransferRetainedMemoryTo(initialResult);
                executionCts.Dispose();
                await rootContext.DisposeAsync();
                return initialResult;
            }

            rootContext.ActivateIncrementalPlans(operationPlan, sanitizedVariables);
            var activeDeliveryGroups = rootContext.ActiveDeliveryGroups;

            var pendingResults = ImmutableList.CreateBuilder<PendingResult>();
            foreach (var deliveryGroup in operationPlan.DeliveryGroups)
            {
                if (deliveryGroup.Parent is not null || !activeDeliveryGroups.IsSet(deliveryGroup.Id))
                {
                    continue;
                }

                pendingResults.Add(new PendingResult(
                    deliveryGroup.Id,
                    operationPlan.GetDeliveryPath(deliveryGroup.Id).PendingPath,
                    deliveryGroup.Label));
            }

            initialResult.HasNext = pendingResults.Count > 0;
            initialResult.Pending = pendingResults.ToImmutable();

            if (pendingResults.Count == 0)
            {
                rootContext.TransferRetainedMemoryTo(initialResult);
                executionCts.Dispose();
                await rootContext.DisposeAsync();
                return initialResult;
            }

            var stream = new ResponseStream(
                () => CreateIncrementalStream(
                    requestContext,
                    sanitizedVariables,
                    policyResult,
                    operationPlan,
                    initialResult,
                    rootContext,
                    cancellationToken),
                ExecutionResultKind.DeferredResult);

            stream.RegisterForCleanup(rootContext);
            stream.RegisterForCleanup(executionCts);
            return stream;
        }
        catch (Exception)
        {
            executionCts.Dispose();
            await rootContext.DisposeAsync();
            throw;
        }
    }

    private static async IAsyncEnumerable<OperationResult> CreateIncrementalStream(
        RequestContext requestContext,
        IVariableValueCollection variables,
        PolicyEvaluationResult policyResult,
        OperationPlan operationPlan,
        OperationResult initialResult,
        OperationPlanContext rootContext,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Yield the initial result first.
        yield return initialResult;

        var requestArena = rootContext.Memory;
        var incrementalPlans = operationPlan.IncrementalPlans;
        var activeDeliveryGroups = rootContext.ActiveDeliveryGroups;
        var runningIncrementalPlans = rootContext.RunningIncrementalPlans;

        // Per-delivery-group completion tracking. A delivery group is considered
        // complete when every incremental plan whose DeliveryGroups contains it has
        // finished. We also track which incremental plans are "active" so an inactive
        // @defer(if: false) group does not block completion accounting.
        var pendingCountByDeliveryGroup = new Dictionary<int, int>();
        for (var i = 0; i < incrementalPlans.Length; i++)
        {
            if (!runningIncrementalPlans.IsSet(i))
            {
                continue;
            }

            foreach (var deliveryGroup in incrementalPlans[i].DeliveryGroups)
            {
                if (!activeDeliveryGroups.IsSet(deliveryGroup.Id))
                {
                    continue;
                }

                pendingCountByDeliveryGroup[deliveryGroup.Id] =
                    pendingCountByDeliveryGroup.GetValueOrDefault(deliveryGroup.Id) + 1;
            }
        }

        // Active top-level incremental plans start immediately. Nested
        // incremental plans start when their parent delivery group has completed.
        //
        // Keep completed parent contexts available while nested incremental
        // plans are starting. Stored contexts are disposed when the iterator
        // finishes.
        var started = new HashSet<IncrementalPlan>();
        var incrementalPlanContexts = new Dictionary<IncrementalPlan, OperationPlanContext>();
        var channel = Channel.CreateUnbounded<IncrementalPlanResult>();
        var pendingIncrementalPlanCount = 0;

        try
        {
            for (var i = 0; i < incrementalPlans.Length; i++)
            {
                var incrementalPlan = incrementalPlans[i];

                if (!runningIncrementalPlans.IsSet(i) || incrementalPlan.DeliveryGroups[0].Parent is not null)
                {
                    continue;
                }

                started.Add(incrementalPlan);
                pendingIncrementalPlanCount++;
                BeginIncrementalPlan(
                    requestContext,
                    variables,
                    policyResult,
                    incrementalPlan,
                    rootContext.GetResultStoreForChildDefer(),
                    channel.Writer,
                    requestArena,
                    cancellationToken);
            }

            // Track which delivery groups we have already announced as pending so
            // we do not re-announce nested groups multiple times when they belong
            // to more than one incremental plan.
            var announcedDeliveryGroupIds = new HashSet<int>();
            foreach (var deliveryGroup in operationPlan.DeliveryGroups)
            {
                if (deliveryGroup.Parent is null && activeDeliveryGroups.IsSet(deliveryGroup.Id))
                {
                    announcedDeliveryGroupIds.Add(deliveryGroup.Id);
                }
            }

            // Yield results as they complete.
            while (pendingIncrementalPlanCount > 0 && !cancellationToken.IsCancellationRequested)
            {
                var (incrementalPlan, incrementalPlanContext, result, error) = await channel.Reader.ReadAsync(cancellationToken);
                pendingIncrementalPlanCount--;

                // Register the completed incremental plan's context so any nested
                // defer launched below can source its parent store from this
                // immediately enclosing incremental plan rather than the root plan.
                if (incrementalPlanContext is not null)
                {
                    incrementalPlanContexts[incrementalPlan] = incrementalPlanContext;
                }

                // Start nested incremental plans whose parent delivery group
                // belongs to the just-completed incremental plan, then mark
                // their delivery groups as pending on the outgoing result.
                var childPending = ImmutableList.CreateBuilder<PendingResult>();
                for (var i = 0; i < incrementalPlans.Length; i++)
                {
                    var candidate = incrementalPlans[i];

                    if (!runningIncrementalPlans.IsSet(i))
                    {
                        continue;
                    }

                    if (started.Contains(candidate))
                    {
                        continue;
                    }

                    var candidateParent = candidate.DeliveryGroups[0].Parent;
                    if (candidateParent is null)
                    {
                        continue;
                    }

                    var parentBelongsToJustCompleted = false;
                    foreach (var deliveryGroup in incrementalPlan.DeliveryGroups)
                    {
                        if (ReferenceEquals(deliveryGroup, candidateParent))
                        {
                            parentBelongsToJustCompleted = true;
                            break;
                        }
                    }

                    if (!parentBelongsToJustCompleted)
                    {
                        continue;
                    }

                    // Nested plans resolve requirements from the immediate
                    // enclosing plan when available.
                    var parentStore = incrementalPlanContext?.GetResultStoreForChildDefer()
                        ?? rootContext.GetResultStoreForChildDefer();

                    started.Add(candidate);
                    pendingIncrementalPlanCount++;
                    BeginIncrementalPlan(
                        requestContext,
                        variables,
                        policyResult,
                        candidate,
                        parentStore,
                        channel.Writer,
                        requestArena,
                        cancellationToken);

                    foreach (var deliveryGroup in candidate.DeliveryGroups)
                    {
                        if (!activeDeliveryGroups.IsSet(deliveryGroup.Id))
                        {
                            continue;
                        }

                        if (!announcedDeliveryGroupIds.Add(deliveryGroup.Id))
                        {
                            continue;
                        }

                        childPending.Add(new PendingResult(
                            deliveryGroup.Id,
                            operationPlan.GetDeliveryPath(deliveryGroup.Id).PendingPath,
                            deliveryGroup.Label));
                    }
                }

                // Use the deepest delivery group path for this incremental
                // plan. Ties are broken by the smallest DeliveryGroup.Id.
                var bestDeliveryGroup = PickBestDeliveryGroup(incrementalPlan);

                // Build the result for this incremental plan and update
                // delivery group completion state.
                var completed = ImmutableList.CreateBuilder<CompletedResult>();
                OperationResult payload;

                if (error is not null)
                {
                    var errorObj = ErrorBuilder.New()
                        .SetMessage(error.Message)
                        .Build();
                    payload = OperationResult.FromError(errorObj);
                    CompleteDeliveryGroupsForIncrementalPlan(
                        incrementalPlan,
                        activeDeliveryGroups,
                        pendingCountByDeliveryGroup,
                        completed,
                        errors: [errorObj]);
                }
                else if (result is not null)
                {
                    payload = result;

                    // Use the selected delivery group's path to produce the
                    // incremental result data for this plan.
                    if (result.Data.HasValue
                        && !result.Data.Value.IsValueNull
                        && TryCreateIncrementalResults(
                            result.Data.Value,
                            bestDeliveryGroup,
                            operationPlan.GetDeliveryPath(bestDeliveryGroup.Id).PendingFieldCount,
                            result.Errors.Count > 0 ? result.Errors : null,
                            out var incrementalResults))
                    {
                        payload.Incremental = incrementalResults;
                    }

                    CompleteDeliveryGroupsForIncrementalPlan(
                        incrementalPlan,
                        activeDeliveryGroups,
                        pendingCountByDeliveryGroup,
                        completed,
                        errors: result.Errors.Count > 0 && payload.Incremental.Count == 0
                            ? result.Errors
                            : null);
                }
                else
                {
                    // Incremental plan with no execution result: all fields may
                    // have been conditional and excluded. Report a successful
                    // completion with no data.
                    var placeholder = ErrorBuilder.New()
                        .SetMessage("placeholder")
                        .Build();
                    payload = OperationResult.FromError(placeholder);
                    CompleteDeliveryGroupsForIncrementalPlan(
                        incrementalPlan,
                        activeDeliveryGroups,
                        pendingCountByDeliveryGroup,
                        completed,
                        errors: null);
                }

                // Set Completed before clearing top-level errors.
                if (completed.Count > 0)
                {
                    payload.Completed = completed.ToImmutable();
                }

                if (childPending.Count > 0)
                {
                    payload.Pending = childPending.ToImmutable();
                }

                // Incremental results do not carry root data or top-level errors.
                payload.Data = null;
                if (payload.Errors.Count > 0)
                {
                    payload.Errors = [];
                }

                payload.HasNext = pendingIncrementalPlanCount > 0;
                yield return payload;
            }

            // The stream was read to completion, so the initial plan and every incremental plan have
            // finished writing into the single request arena.
            //
            // Sealing it here lets its pages be  returned to the pool when the stream result is disposed.
            // On early disposal or cancellation we never reach this point and the arena is abandoned instead,
            // because an in-flight incremental plan may still write to it.
            requestArena.Seal();
        }
        finally
        {
            // Dispose completed incremental plan contexts after the stream
            // finishes. The root context is owned by the surrounding stream.
            foreach (var incrementalPlanContext in incrementalPlanContexts.Values)
            {
                await incrementalPlanContext.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// Starts an incremental plan and publishes completion to the channel.
    /// Plans without execution nodes complete without running work.
    /// </summary>
    private static void BeginIncrementalPlan(
        RequestContext requestContext,
        IVariableValueCollection variables,
        PolicyEvaluationResult policyResult,
        IncrementalPlan incrementalPlan,
        FetchResultStore parentResultStore,
        ChannelWriter<IncrementalPlanResult> completion,
        MemoryArena requestArena,
        CancellationToken cancellationToken)
    {
        if (incrementalPlan.AllNodes.IsEmpty)
        {
            completion.TryWrite(new IncrementalPlanResult(incrementalPlan, null, null, null));
            return;
        }

        var executionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var context = requestContext.Schema.Services.GetRequiredService<OperationPlanContextPool>().Rent();

        try
        {
            // Reuse the single request arena instead of minting a per-plan arena: the request
            // executor has already detached it from the request context, so it is supplied
            // explicitly here.
            context.Initialize(
                requestContext,
                variables,
                variableIndex: -1,
                policyResult,
                incrementalPlan,
                executionCts,
                requestArena);

            // Copy parent-scope requirements into the child context.
            CollectIncrementalPlanRequirements(parentResultStore, incrementalPlan, context);
        }
        catch
        {
            _ = context.DisposeAsync();
            executionCts.Dispose();
            throw;
        }

        // Ownership of context and executionCts passes to ExecuteIncrementalPlan.
        _ = ExecuteIncrementalPlan(context, incrementalPlan, executionCts, completion, cancellationToken);
    }

    private static async Task ExecuteIncrementalPlan(
        OperationPlanContext context,
        IOperationPlan plan,
        CancellationTokenSource executionCts,
        ChannelWriter<IncrementalPlanResult> completion,
        CancellationToken cancellationToken)
    {
        var incrementalPlan = (IncrementalPlan)plan;

        try
        {
            context.Begin();

            await ExecuteQueryAsync(context, plan, executionCts.Token);

            // Keep result resources available for nested incremental plans.
            var deferredResult = context.Complete(retainMemoryForDefer: true);
            await completion.WriteAsync(
                new IncrementalPlanResult(incrementalPlan, context, deferredResult, null),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Signal cancellation so the consumer's counter balances; the
            // context is handed back on the channel so the iterator can
            // dispose it as part of its finally-block cleanup.
            await completion.WriteAsync(
                new IncrementalPlanResult(incrementalPlan, context, null, null),
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            await completion.WriteAsync(
                new IncrementalPlanResult(incrementalPlan, context, null, ex),
                CancellationToken.None);
        }
        finally
        {
            executionCts.Dispose();
        }
    }

    /// <summary>
    /// Collects requirements satisfied by the enclosing plan scope and
    /// installs their values on the child context.
    /// </summary>
    private static void CollectIncrementalPlanRequirements(
        FetchResultStore parentResultStore,
        IncrementalPlan incrementalPlan,
        OperationPlanContext childContext)
    {
        var collected = CollectParentScopeRequirements(incrementalPlan);
        if (collected.Count == 0)
        {
            return;
        }

        var anchor = collected[0].Path;
        for (var i = 1; i < collected.Count; i++)
        {
            if (!collected[i].Path.Equals(anchor))
            {
                throw new InvalidOperationException(
                    "Deferred incremental plan has parent-sourced requirements at different anchor paths; "
                    + "one-time materialization assumes a single anchor.");
            }
        }

        var requirementSpan = new OperationRequirement[collected.Count];
        var keys = new HashSet<string>(collected.Count, StringComparer.Ordinal);
        for (var i = 0; i < collected.Count; i++)
        {
            requirementSpan[i] = collected[i];
            keys.Add(collected[i].Key);
        }

        var parentValues = parentResultStore.CreateVariableValueSets(
            anchor,
            requestVariables: [],
            requirementSpan);

        childContext.SetRequirements(parentValues, keys);
    }

    private static List<OperationRequirement> CollectParentScopeRequirements(IncrementalPlan incrementalPlan)
    {
        var collected = new List<OperationRequirement>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var node in incrementalPlan.AllNodes)
        {
            switch (node)
            {
                case OperationExecutionNode op when !op.ParentDependencies.IsEmpty:
                    AppendRequirements(op.Requirements, collected, seen);
                    break;

                case ApolloOperationExecutionNode apolloOp when !apolloOp.ParentDependencies.IsEmpty:
                    AppendRequirements(apolloOp.Requirements, collected, seen);
                    break;

                case OperationBatchExecutionNode batch:
                    foreach (var definition in batch.Operations)
                    {
                        if (!definition.ParentDependencies.IsEmpty)
                        {
                            AppendRequirements(definition.Requirements, collected, seen);
                        }
                    }
                    break;

                case ApolloOperationBatchExecutionNode apolloBatch:
                    foreach (var definition in apolloBatch.Operations)
                    {
                        if (!definition.ParentDependencies.IsEmpty)
                        {
                            AppendRequirements(definition.Requirements, collected, seen);
                        }
                    }
                    break;
            }
        }

        return collected;
    }

    private static void AppendRequirements(
        ReadOnlySpan<OperationRequirement> requirements,
        List<OperationRequirement> collected,
        HashSet<string> seen)
    {
        foreach (var requirement in requirements)
        {
            if (seen.Add(requirement.Key))
            {
                collected.Add(requirement);
            }
        }
    }

    /// <summary>
    /// Selects the delivery group used to anchor an incremental result.
    /// The group with the deepest path is selected.
    /// Ties are broken by the smallest <see cref="DeliveryGroup.Id"/>.
    /// </summary>
    private static DeliveryGroup PickBestDeliveryGroup(IncrementalPlan incrementalPlan)
    {
        var best = incrementalPlan.DeliveryGroups[0];
        var bestLength = best.Path?.Length ?? 0;

        for (var i = 1; i < incrementalPlan.DeliveryGroups.Length; i++)
        {
            var candidate = incrementalPlan.DeliveryGroups[i];
            var candidateLength = candidate.Path?.Length ?? 0;

            if (candidateLength > bestLength)
            {
                best = candidate;
                bestLength = candidateLength;
            }
        }

        return best;
    }

    private static void CompleteDeliveryGroupsForIncrementalPlan(
        IncrementalPlan incrementalPlan,
        ConditionFlags activeDeliveryGroups,
        Dictionary<int, int> pendingCountByDeliveryGroup,
        ImmutableList<CompletedResult>.Builder completed,
        IReadOnlyList<IError>? errors)
    {
        foreach (var deliveryGroup in incrementalPlan.DeliveryGroups)
        {
            if (!activeDeliveryGroups.IsSet(deliveryGroup.Id))
            {
                continue;
            }

            if (!pendingCountByDeliveryGroup.TryGetValue(deliveryGroup.Id, out var count))
            {
                continue;
            }

            count--;
            if (count <= 0)
            {
                pendingCountByDeliveryGroup.Remove(deliveryGroup.Id);
                completed.Add(errors is { Count: > 0 }
                    ? new CompletedResult(deliveryGroup.Id, errors)
                    : new CompletedResult(deliveryGroup.Id));
            }
            else
            {
                pendingCountByDeliveryGroup[deliveryGroup.Id] = count;
            }
        }
    }

    /// <summary>
    /// Produces <see cref="IncrementalObjectResult"/> entries whose logical root
    /// is the subtree at the best delivery group's path within the deferred
    /// plan's composite result. The incremental delivery contract requires
    /// <c>incremental.data</c> to be a map of fields to merge at the pending
    /// path, not the fully rooted result. When the delivery path crosses a list,
    /// the pending path ends at the first list and each concrete descendant is
    /// emitted with a relative field-and-index <c>subPath</c>.
    /// </summary>
    private static bool TryCreateIncrementalResults(
        OperationResultData rootData,
        DeliveryGroup bestDeliveryGroup,
        int pendingFieldCount,
        ImmutableList<IError>? errors,
        out ImmutableList<IIncrementalResult> incrementalResults)
    {
        if (rootData.Value is not CompositeResultDocument document)
        {
            throw new InvalidOperationException(
                "Deferred result data must be backed by a composite result document.");
        }

        var selectionPath = bestDeliveryGroup.Path ?? SelectionPath.Root;
        var builder = ImmutableList.CreateBuilder<IIncrementalResult>();

        CollectIncrementalResults(
            document,
            document.Data,
            selectionPath,
            segmentIndex: 0,
            fieldIndex: 0,
            pendingFieldCount,
            Path.Root,
            bestDeliveryGroup.Id,
            errors,
            builder);

        incrementalResults = builder.ToImmutable();
        return incrementalResults.Count > 0;
    }

    private static void CollectIncrementalResults(
        CompositeResultDocument document,
        CompositeResultElement element,
        SelectionPath selectionPath,
        int segmentIndex,
        int fieldIndex,
        int pendingFieldCount,
        Path subPath,
        int deliveryGroupId,
        ImmutableList<IError>? errors,
        ImmutableList<IIncrementalResult>.Builder results)
    {
        if (element.IsNullMarker)
        {
            if (HasRemainingFieldSegments(selectionPath, segmentIndex))
            {
                return;
            }
        }
        else if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return;
        }

        if (element.ValueKind is JsonValueKind.Array && !element.IsNullMarker)
        {
            var length = element.GetArrayLength();

            for (var i = 0; i < length; i++)
            {
                CollectIncrementalResults(
                    document,
                    element[i],
                    selectionPath,
                    segmentIndex,
                    fieldIndex,
                    pendingFieldCount,
                    subPath.Append(i),
                    deliveryGroupId,
                    errors,
                    results);
            }

            return;
        }

        if (segmentIndex == selectionPath.Length)
        {
            results.Add(
                new IncrementalObjectResult(
                    deliveryGroupId,
                    errors,
                    subPath.IsRoot ? null : subPath,
                    CreateIncrementalData(document, element)));
            return;
        }

        var segment = selectionPath[segmentIndex];

        if (segment.Kind is not SelectionPathSegmentKind.Field)
        {
            CollectIncrementalResults(
                document,
                element,
                selectionPath,
                segmentIndex + 1,
                fieldIndex,
                pendingFieldCount,
                subPath,
                deliveryGroupId,
                errors,
                results);
            return;
        }

        if (element.ValueKind is not JsonValueKind.Object
            || !element.TryGetProperty(segment.Name, out var next))
        {
            return;
        }

        CollectIncrementalResults(
            document,
            next,
            selectionPath,
            segmentIndex + 1,
            fieldIndex + 1,
            pendingFieldCount,
            fieldIndex < pendingFieldCount ? subPath : subPath.Append(segment.Name),
            deliveryGroupId,
            errors,
            results);
    }

    private static bool HasRemainingFieldSegments(SelectionPath selectionPath, int segmentIndex)
    {
        for (var i = segmentIndex; i < selectionPath.Length; i++)
        {
            if (selectionPath[i].Kind is SelectionPathSegmentKind.Field)
            {
                return true;
            }
        }

        return false;
    }

    private static OperationResultData CreateIncrementalData(
        CompositeResultDocument document,
        CompositeResultElement element)
        // MemoryHolder is intentionally not carried over. The surrounding
        // OperationResult already owns the composite document's lifetime, and
        // the IncrementalObjectResult is a non-owning view over it.
        => new(
            document,
            isValueNull: element.IsNullMarker,
            new DeferredPayloadDataFormatter(element),
            memoryHolder: null);

    public static async Task<IExecutionResult> SubscribeAsync(
        RequestContext requestContext,
        OperationPlan operationPlan,
        CancellationToken cancellationToken)
    {
        // subscription plans must have a single root,
        // which represents the subscription to a source schema.
        var root = operationPlan.RootNodes.Single();

        // We create a new CancellationTokenSource that can be used to halt the execution engine,
        // without also cancelling the entire request pipeline.
        var executionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        OperationPlanContext? context = null;
        CancellationTokenRegistration? cancellationRegistration = null;

        try
        {
            context = requestContext.Schema.Services.GetRequiredService<OperationPlanContextPool>().Rent();
            context.Initialize(
                requestContext,
                requestContext.VariableValues[0],
                variableIndex: -1,
                requestContext.GetPolicyEvaluationResult(0),
                operationPlan,
                executionCts);

            var subscriptionResult = root switch
            {
                OperationExecutionNode subscriptionNode => subscriptionNode.Subscribe(context),
                EventStreamExecutionNode eventStreamNode => eventStreamNode.Subscribe(context),
                _ => throw new InvalidOperationException("The specified operation plan is not supported.")
            };
            var executionState = context.ExecutionState;

            cancellationRegistration = executionCts.Token.Register(
                static state => Unsafe.As<AsyncAutoResetEvent>(state)!.TryResetToIdle(),
                executionState.Signal);

            if (subscriptionResult.Status is not ExecutionStatus.Success)
            {
                throw new InvalidOperationException("We could not subscribe to the underlying source schema.");
            }

            // The subscription setup is complete and nothing writes into the subscribe-scoped request
            // arena anymore; each event rents its own arena. Sealing it here lets its pages be returned
            // to the pool once the subscription result is disposed. If the setup fails we never get here
            // and the unsealed arena is abandoned instead.
            requestContext.Memory?.Seal();

            var subscriptionEnumerable = CreateResponseStream(
                context,
                root,
                subscriptionResult,
                requestContext.Schema.Services.GetService<ExecutionConcurrencyGate>(),
                requestContext.Schema.GetRequestOptions().ExecutionTimeout,
                executionCts.Token,
                cancellationToken);

            var stream = new ResponseStream(() => subscriptionEnumerable);
            stream.RegisterForCleanup(context);
            stream.RegisterForCleanup(executionCts);
            return stream;
        }
        catch (NullConditionVariableException)
        {
            return await SubscribeWithNullConditionVariablesAsync(
                context!,
                root,
                requestContext,
                operationPlan,
                executionCts,
                cancellationToken);
        }
        catch (Exception)
        {
            executionCts.Dispose();

            if (cancellationRegistration is { } r)
            {
                await r.DisposeAsync();
            }

            if (context is { } c)
            {
                await c.DisposeAsync();
            }

            throw;
        }
    }

    private static async Task<IExecutionResult> SubscribeWithNullConditionVariablesAsync(
        OperationPlanContext context,
        ExecutionNode root,
        RequestContext requestContext,
        OperationPlan operationPlan,
        CancellationTokenSource executionCts,
        CancellationToken cancellationToken)
    {
        CancellationTokenRegistration? cancellationRegistration = null;

        try
        {
            var variables = requestContext.VariableValues[0];
            var operation = operationPlan.Operation;
            var sanitizedVariables = NullConditionVariableHandler.SanitizeVariables(operation, variables);

            context.Initialize(
                requestContext,
                sanitizedVariables,
                variableIndex: -1,
                requestContext.GetPolicyEvaluationResult(0),
                operationPlan,
                executionCts);

            if (NullConditionVariableHandler.HasRootInvalidCondition(operation, variables))
            {
                context.Begin();
                context.FinalizeInvalidConditions(variables);
                var result = context.Complete();
                executionCts.Dispose();
                await context.DisposeAsync();
                return result;
            }

            var subscriptionResult = root switch
            {
                OperationExecutionNode subscriptionNode => subscriptionNode.Subscribe(context),
                EventStreamExecutionNode eventStreamNode => eventStreamNode.Subscribe(context),
                _ => throw new InvalidOperationException("The specified operation plan is not supported.")
            };
            var executionState = context.ExecutionState;

            cancellationRegistration = executionCts.Token.Register(
                static state => Unsafe.As<AsyncAutoResetEvent>(state)!.TryResetToIdle(),
                executionState.Signal);

            if (subscriptionResult.Status is not ExecutionStatus.Success)
            {
                throw new InvalidOperationException("We could not subscribe to the underlying source schema.");
            }

            requestContext.Memory?.Seal();

            var subscriptionEnumerable = CreateResponseStream(
                context,
                root,
                subscriptionResult,
                requestContext.Schema.Services.GetService<ExecutionConcurrencyGate>(),
                requestContext.Schema.GetRequestOptions().ExecutionTimeout,
                executionCts.Token,
                cancellationToken,
                variables);

            var stream = new ResponseStream(() => subscriptionEnumerable);
            stream.RegisterForCleanup(context);
            stream.RegisterForCleanup(executionCts);
            return stream;
        }
        catch (Exception)
        {
            executionCts.Dispose();

            if (cancellationRegistration is { } r)
            {
                await r.DisposeAsync();
            }

            await context.DisposeAsync();
            throw;
        }
    }

    private static async Task ExecuteQueryAsync(
        OperationPlanContext context,
        IOperationPlan plan,
        CancellationToken cancellationToken)
    {
        var executionState = context.ExecutionState;

        await using var cancellationRegistration = cancellationToken.Register(
            static state => Unsafe.As<AsyncAutoResetEvent>(state)!.TryResetToIdle(),
            executionState.Signal);

        // GraphQL queries allow us to execute the plan by using full parallelism.
        // We fill the backlog with all nodes from the operation plan.
        executionState.FillBacklog(plan);

        // Then we start all root nodes as they can be processed in parallel.
        foreach (var root in plan.RootNodes)
        {
            executionState.StartNode(context, root, cancellationToken);
        }

        while (!cancellationToken.IsCancellationRequested && executionState.IsProcessing())
        {
            while (executionState.TryDequeuePendingMerge(out var merge))
            {
                executionState.ApplyMerge(context, merge);
            }

            while (executionState.TryDequeueCompletedResult(out var result))
            {
                while (executionState.TryDequeuePendingMerge(out var merge))
                {
                    executionState.ApplyMerge(context, merge);
                }

                result = executionState.ApplyPendingMergeFailure(result);
                var node = plan.GetNodeById(result.Id);
                executionState.CompleteNode(plan, node, result);
            }

            if (!cancellationToken.IsCancellationRequested)
            {
                executionState.EnqueueNextNodes(context, cancellationToken);
            }

            if (cancellationToken.IsCancellationRequested || !executionState.IsProcessing())
            {
                break;
            }

            // The signal will be set every time a node completes and will release the executor
            // from the async wait to go through the completed results.
            await executionState.Signal;
        }

        await DrainActiveNodesAsync(plan, executionState);
        executionState.ThrowIfFailed();

        if (context.CollectTelemetry)
        {
            context.Traces = executionState.Traces.ToImmutableDictionary();
        }
    }

    private static async Task ExecuteMutationAsync(
        OperationPlanContext context,
        IOperationPlan plan,
        CancellationToken cancellationToken)
    {
        var executionState = context.ExecutionState;

        await using var cancellationRegistration = cancellationToken.Register(
            static state => Unsafe.As<AsyncAutoResetEvent>(state)!.TryResetToIdle(),
            executionState.Signal);

        // For mutations, we fill the backlog with all nodes from the operation plan just like for queries.
        executionState.FillBacklog(plan);

        // The difference here is that the planner has one root node for each mutation field.
        // We execute the root nodes one after the other to cater for the GraphQL spec mutation algorithm
        // that requires sequential execution the roots but allows for parallel execution of their subtrees.
        foreach (var root in plan.RootNodes)
        {
            // We start the first root ...
            executionState.StartNode(context, root, cancellationToken);

            // ... and then process the subtree until its complete.
            // This is why in the mutation algorithm check for `HasActiveNodes` instead of `IsProcessing` which
            // would be true as long as there are items on the backlog. `HasActiveNodes` however will be true
            // as long as there are active nodes that result from processing the current subtree.
            while (!cancellationToken.IsCancellationRequested && executionState.HasActiveNodes())
            {
                while (executionState.TryDequeuePendingMerge(out var merge))
                {
                    executionState.ApplyMerge(context, merge);
                }

                while (executionState.TryDequeueCompletedResult(out var result))
                {
                    while (executionState.TryDequeuePendingMerge(out var merge))
                    {
                        executionState.ApplyMerge(context, merge);
                    }

                    result = executionState.ApplyPendingMergeFailure(result);
                    var node = plan.GetNodeById(result.Id);
                    executionState.CompleteNode(plan, node, result);
                }

                if (!cancellationToken.IsCancellationRequested)
                {
                    executionState.EnqueueNextNodes(context, cancellationToken);
                }

                if (cancellationToken.IsCancellationRequested || !executionState.HasActiveNodes())
                {
                    break;
                }

                // The signal will be set every time a node completes and will release the executor
                // from the async wait to go through the completed results.
                await executionState.Signal;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }

        await DrainActiveNodesAsync(plan, executionState);
        executionState.ThrowIfFailed();

        if (context.CollectTelemetry)
        {
            context.Traces = executionState.Traces.ToImmutableDictionary();
        }
    }

    private static async IAsyncEnumerable<OperationResult> CreateResponseStream(
        OperationPlanContext context,
        ExecutionNode subscriptionNode,
        SubscriptionResult subscriptionResult,
        ExecutionConcurrencyGate? concurrencyGate,
        TimeSpan eventTimeout,
        [EnumeratorCancellation] CancellationToken executionCancellationToken,
        CancellationToken requestCancellationToken,
        IVariableValueCollection? originalVariables = null)
    {
        var plan = context.OperationPlan;
        var executionState = context.ExecutionState;

        await using var cancellationRegistration = executionCancellationToken.Register(
            static state => Unsafe.As<AsyncAutoResetEvent>(state)!.TryResetToIdle(),
            executionState.Signal);

        // We allocate one CancellationTokenSource per subscription and reuse it across
        // healthy events via TryReset(). If a cancellation is requested because of
        // null-propagation to the root, we replace the source before the next event.
        // The execution token is linked in so that client-abort / server-shutdown still
        // propagates.
        var (eventCts, eventCtsRegistration) = CreateEventCancellation();

        var schemaName = GetSubscriptionSchemaName(context, subscriptionNode);

        try
        {
            await foreach (var eventArgs in subscriptionResult.ReadStreamAsync()
                .WithCancellation(executionCancellationToken))
            {
                using var scope = context.DiagnosticEvents.OnSubscriptionEvent(
                    context,
                    subscriptionNode,
                    schemaName,
                    subscriptionResult.Id);

                OperationResult result;

                var gateAcquired = false;

                // An error reported between events (a failed source read) can null-propagate
                // to the root and cancel the shared event source before this event is armed.
                // A cancelled source cannot be reset, so swap in a fresh one (and re-link
                // client-abort / shutdown) so that the event starts with a live timeout budget.
                if (eventCts.IsCancellationRequested && !executionCancellationToken.IsCancellationRequested)
                {
                    await eventCtsRegistration.DisposeAsync();
                    eventCts.Dispose();
                    (eventCts, eventCtsRegistration) = CreateEventCancellation();
                }

                // Arm the shared CTS for this event and derive the per-event token so
                // that each event is bounded by the configured execution timeout.
                eventCts.CancelAfter(eventTimeout);
                var eventToken = eventCts.Token;

                try
                {
                    if (concurrencyGate is { IsEnabled: true })
                    {
                        await concurrencyGate.WaitAsync(eventToken).ConfigureAwait(false);
                        gateAcquired = true;
                    }

                    context.Begin(eventArgs.StartTimestamp, eventArgs.Activity?.TraceId.ToHexString());

                    executionState.Reset();

                    executionState.FillBacklog(plan);
                    executionState.EnqueueForCompletion(
                        new ExecutionNodeResult(
                            subscriptionNode.Id,
                            eventArgs.Activity,
                            eventArgs.Status,
                            eventArgs.Duration,
                            Exception: null,
                            DependentsToExecute: eventArgs.DependentsToExecute,
                            SkippedDefinitions: [],
                            VariableValueSets: eventArgs.VariableValueSets));

                    while (!eventToken.IsCancellationRequested && executionState.IsProcessing())
                    {
                        while (executionState.TryDequeuePendingMerge(out var merge))
                        {
                            executionState.ApplyMerge(context, merge);
                        }

                        while (executionState.TryDequeueCompletedResult(out var nodeResult))
                        {
                            while (executionState.TryDequeuePendingMerge(out var merge))
                            {
                                executionState.ApplyMerge(context, merge);
                            }

                            nodeResult = executionState.ApplyPendingMergeFailure(nodeResult);
                            var node = plan.GetNodeById(nodeResult.Id);
                            executionState.CompleteNode(plan, node, nodeResult);
                        }

                        if (!eventToken.IsCancellationRequested)
                        {
                            executionState.EnqueueNextNodes(context, eventToken);
                        }

                        if (eventToken.IsCancellationRequested || !executionState.IsProcessing())
                        {
                            break;
                        }

                        // The signal will be set every time a node completes and will release the executor
                        // from the async wait to go through the completed results.
                        await executionState.Signal;
                    }

                    // The context is shared across events and the next event resets the
                    // execution state, so we must let this event's in-flight sibling nodes
                    // finish and account for their completions before that reset. Otherwise
                    // a late completion would poison the next event.
                    await DrainActiveNodesAsync(plan, executionState);
                    executionState.ThrowIfFailed();

                    // If the original CancellationToken of the request was cancelled,
                    // the Execution nodes and the PlanExecutor should have been gracefully cancelled,
                    // so we throw here to properly cancel the request execution.
                    requestCancellationToken.ThrowIfCancellationRequested();

                    // If the event token was cancelled by a genuine timeout or abort, tear the
                    // stream down. A root-null halt also cancels the event token, but that is benign
                    // (the result is a settled {data: null, errors: [...]}), so we keep the stream
                    // alive and let context.Complete() produce it.
                    if (!executionState.ProcessingCompletedEarly)
                    {
                        eventToken.ThrowIfCancellationRequested();
                    }

                    if (originalVariables is not null)
                    {
                        context.FinalizeInvalidConditions(originalVariables);
                    }

                    result = context.Complete(reusable: true);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    context.DiagnosticEvents.SubscriptionEventError(
                        context,
                        subscriptionNode,
                        schemaName,
                        subscriptionResult.Id,
                        ex);
                    throw;
                }
                finally
                {
                    // disposing the eventArgs disposes the telemetry scope.
                    eventArgs.Dispose();

                    if (gateAcquired)
                    {
                        concurrencyGate!.Release();
                    }

                    if (executionState.ProcessingCompletedEarly)
                    {
                        // A root-null halt cancelled the event source. A cancelled source cannot be
                        // reset, so swap in a fresh one (and re-link client-abort / shutdown) for the
                        // next event. This only happens on events that null-propagate to the root.
                        await eventCtsRegistration.DisposeAsync();
                        eventCts.Dispose();
                        (eventCts, eventCtsRegistration) = CreateEventCancellation();
                    }
                    else
                    {
                        // Healthy event: reset the shared source so the next event starts with a
                        // fresh timeout budget and no allocation. If TryReset() returns false the
                        // source was cancelled by a timeout or client-abort; the thrown
                        // OperationCanceledException has already propagated and the enumerator
                        // surfaces the teardown.
                        eventCts.TryReset();
                    }
                }

                yield return result;

                // Execution resumes here only after the consumer finished writing the
                // yielded result to the client and asked for the next event. Record the
                // delivery before the event scope is disposed at the end of this loop
                // iteration, so a client abort that races the resume cannot erase the
                // delivered event's success status. An event whose write failed never
                // resumes the stream and therefore is never reported as delivered.
                context.DiagnosticEvents.SubscriptionEventDelivered(
                    context,
                    subscriptionNode,
                    schemaName,
                    subscriptionResult.Id);
            }
        }
        finally
        {
            await eventCtsRegistration.DisposeAsync();
            eventCts?.Dispose();
        }

        // Creates a fresh event-scoped cancellation source, links client-abort / shutdown into it,
        // and installs it as the engine's cancellation source for the next event.
        (CancellationTokenSource Source, CancellationTokenRegistration Registration) CreateEventCancellation()
        {
            var cts = new CancellationTokenSource();
            var registration = executionCancellationToken.UnsafeRegister(
                static state => Unsafe.As<CancellationTokenSource>(state)!.Cancel(),
                cts);
            executionState.SetCancellationSource(cts);
            return (cts, registration);
        }
    }

    private static async ValueTask DrainActiveNodesAsync(
        IOperationPlan plan,
        ExecutionState executionState)
    {
        // When execution halts early (a field error null-bubbled to the root and
        // cancelled the execution, or the request itself was cancelled) sibling node
        // tasks may still be in flight. They close over the pooled context, so we
        // must let them finish and account for their completions before the context
        // returns to the pool. Otherwise a late completion would mutate the state of
        // the next request that reuses this context.
        while (executionState.HasActiveNodes())
        {
            while (executionState.TryDequeueCompletedResult(out var result))
            {
                var node = plan.GetNodeById(result.Id);
                executionState.CompleteNode(plan, node, result);
            }

            if (!executionState.HasActiveNodes())
            {
                break;
            }

            await executionState.Signal;
        }
    }

    private static string GetSubscriptionSchemaName(
        OperationPlanContext context,
        ExecutionNode subscriptionNode)
        => subscriptionNode.SchemaName
            ?? (subscriptionNode is EventStreamExecutionNode ? "event-stream" : context.GetDynamicSchemaName(subscriptionNode));
}
