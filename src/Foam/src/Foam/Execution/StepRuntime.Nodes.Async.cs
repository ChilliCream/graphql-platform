using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Foam;

public sealed partial class StepRuntime
{
    internal ValueTask<Result<TResult>> ExecuteAsync<TRoot, TResult>(
        PlanNode<TRoot, TResult> node,
        TRoot root,
        StepContext context,
        bool admitted = false)
    {
        try
        {
            return ExecuteNodeAsync(node, root, default, context, admitted);
        }
        catch (Exception exception)
        {
            return Faulted<TResult>(exception);
        }
    }

    // Like an async method, preserve the original cancellation exception in a canceled task.
    internal static ValueTask<Result<TResult>> Faulted<TResult>(Exception exception)
    {
        var builder = AsyncValueTaskMethodBuilder<Result<TResult>>.Create();
        builder.SetException(exception);
        return builder.Task;
    }

    internal ValueTask<Result<TResult>> ExecuteNodeAsync<TRoot, TResult>(
        PlanNode<TRoot, TResult> node,
        TRoot root,
        Scope scope,
        StepContext context,
        bool admitted = false)
    {
        var invocation = new AsyncInvocation<TRoot, TResult>(node, root, scope, context, admitted);
        // Start restores ambient context like an async method without awaiting or replacing the task.
        default(AsyncTaskMethodBuilder).Start(ref invocation);
        return invocation.Pending;
    }

    [StackTraceHidden]
    private struct AsyncInvocation<TRoot, TResult>(
        PlanNode<TRoot, TResult> node,
        TRoot root,
        Scope scope,
        StepContext context,
        bool admitted) : IAsyncStateMachine
    {
        public ValueTask<Result<TResult>> Pending { get; private set; }

        [StackTraceHidden]
        public void MoveNext() => Pending = context.Runtime.Start(node, root, scope, context, admitted);

        public readonly void SetStateMachine(IAsyncStateMachine stateMachine) { }
    }

    private ValueTask<Result<TResult>> Start<TRoot, TResult>(
        PlanNode<TRoot, TResult> node,
        TRoot root,
        Scope scope,
        StepContext context,
        bool admitted)
    {
        if (node.CompiledAsync is { } compiled)
        {
            return compiled(ref root, context);
        }

        if (node.AsyncLeafOperation is { } invoke)
        {
            if (!admitted)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
            }

            var pending = invoke(ref root, context);
            return admitted ? AwaitLeafFault(pending) : pending;
        }

        return WalkAsync(node, new RootHolder<TRoot>(root), scope, context);
    }

    // Unmarked leaf plans (hand-written, internal, or generated without runtime async for an async Execute that returns
    // its Result) and leaf plans run directly take the leaf path of Start; a marked leaf step that a walk calls runs
    // through its own entry. An admitted walked child ends like an async method: a leaf task that has already faulted
    // with a cancellation ends canceled. A task that is still running is returned as it is, which costs no extra box,
    // so a later cancellation leaves it faulted, as it does for a leaf plan run directly.
    private static ValueTask<Result<TResult>> AwaitLeafFault<TResult>(ValueTask<Result<TResult>> pending)
        => !pending.IsCompleted || pending.IsCompletedSuccessfully ? pending : Await(pending);

    [StackTraceHidden]
    private static async ValueTask<Result<TResult>> Await<TResult>(ValueTask<Result<TResult>> pending)
        => await pending.ConfigureAwait(false);

    internal ValueTask<Result<TResult>> WalkAsync<TRoot, TResult>(
        PlanNode<TRoot, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
    {
        if (node.CompiledAsync is { } method)
        {
            return method(ref root.Value, context);
        }

        context.CancellationToken.ThrowIfCancellationRequested();
        ValueTask<Result<TResult>> pending;
        try
        {
            pending = node.DispatchAsync(root, scope, context);
        }
        catch
        {
            root.NoteAmbient();
            throw;
        }

        if (pending.IsCompleted)
        {
            root.NoteAmbient();
        }

        return pending;
    }

    // Runs a node that only computes a value or a failure as a part of the operator that contains it.
    private static ValueTask<Result<TResult>> DispatchInline<TRoot, TResult>(
        PlanNode<TRoot, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
    {
        var completed = node.DispatchAsync(root, scope, context);
        root.NoteAmbient();
        return completed;
    }

    internal ValueTask<Result<TResult>> ExecuteCallAsync<TRoot, TStep, TResult>(
        CallNode<TRoot, TStep, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        where TStep : IStep<TResult>
    {
        // The walk admitted this call before invoking the factory. Admission does not extend to later nodes.
        var step = node.Create(ref root.Value, scope);
        return Handlers is { } handlers
            ? HandleAsync(
                handlers,
                new StepCall<TResult, TStep>(step, context)
                {
                    RunsPlan = true,
                    IsAdmitted = true,
                    IsKnownSynchronous = node.IsSynchronous
                },
                PlanCaller<TRoot>.Type,
                node.CallNumber,
                node.RunLocation)
            : ExecutePlanAsync<TResult, TStep>(step.Plan, step, context, admitted: true, node.IsSynchronous);
    }

    internal ValueTask<Result<TResult>> ExecuteCompositionAsync<TRoot, TStep, TResult>(
        CompositionCallNode<TRoot, TStep, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        where TStep : IStep<TResult>
    {
        var plan = node.Plan;
        var callee = node.Create(ref root.Value, scope);
        if (node.IsPrivateComposition)
        {
            return ExecuteNodeAsync(plan, callee, node.CalleeScope(scope), context);
        }

        return Handlers is { } handlers
            ? HandleAsync(
                handlers,
                new StepCall<TResult, TStep>(callee, context) { LinkedPlan = plan, Scope = node.CalleeScope(scope) },
                PlanCaller<TRoot>.Type,
                node.CallNumber,
                node.RunLocation)
            : ExecuteNodeAsync(plan, callee, node.CalleeScope(scope), context);
    }

    internal ValueTask<Result<TResult>> ExecuteThenAsync<TRoot, TSource, TResult>(
        ThenNode<TRoot, TSource, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => root.KeepAmbient(ContinueAsync(node.Source, node.Continuation, root, scope, context));

    // The async helpers below are static: an instance async method stores this in every state machine.
    // They reach the runtime through the context instead.
    private static async ValueTask<Result<TResult>> ContinueAsync<TRoot, TSource, TResult>(
        PlanNode<TRoot, TSource> source,
        LambdaNode<TRoot, TSource, TResult> continuation,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
    {
        var result = await context.Runtime.WalkAsync(source, root, scope, context).ConfigureAwait(false);
        return !result.IsOk ? result.Error
            : continuation.Body is FailNode<TRoot, TResult> { HasCompiledMethod: false } failure
                ? await DispatchInline(failure, root, scope.Bind(continuation.Parameter, result.Value), context)
                    .ConfigureAwait(false)
            : await context
                .Runtime.ExecuteLambdaAsync(continuation, result.Value, root, scope, context)
                .ConfigureAwait(false);
    }

    internal ValueTask<Result<TSource>> ExecuteDoAsync<TRoot, TSource, TAction>(
        DoNode<TRoot, TSource, TAction> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => root.KeepAmbient(DoAsync(node, root, scope, context));

    private static async ValueTask<Result<TSource>> DoAsync<TRoot, TSource, TAction>(
        DoNode<TRoot, TSource, TAction> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
    {
        var source = await context.Runtime.WalkAsync(node.Source, root, scope, context).ConfigureAwait(false);
        if (!source.IsOk)
        {
            return source;
        }

        var action = await context
            .Runtime.ExecuteLambdaAsync(node.Action, source.Value, root, scope, context)
            .ConfigureAwait(false);
        return action.IsOk ? source : action.Error;
    }

    internal ValueTask<Result<TResult>> ExecuteOrElseAsync<TRoot, TResult>(
        OrElseNode<TRoot, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
    {
        var pending = WalkAsync(node.Source, root, scope, context);
        return pending.IsCompletedSuccessfully
            ? DispatchOrElse(node, pending.Result, root, scope, context)
            : AwaitOrElse(node, pending, root, scope, context);
    }

    private static async ValueTask<Result<TResult>> AwaitOrElse<TRoot, TResult>(
        OrElseNode<TRoot, TResult> node,
        ValueTask<Result<TResult>> pending,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => await context
            .Runtime.DispatchOrElse(node, await pending.ConfigureAwait(false), root, scope, context)
            .ConfigureAwait(false);

    private ValueTask<Result<TResult>> DispatchOrElse<TRoot, TResult>(
        OrElseNode<TRoot, TResult> node,
        Result<TResult> source,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => source.IsOk ? new(source) : ExecuteHandlerAsync(node.Handler, source.Error, root, scope, context);

    private ValueTask<Result<TResult>> ExecuteHandlerAsync<TRoot, TResult>(
        LambdaNode<TRoot, Failure, TResult> handler,
        Failure failure,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => handler.Body is FailNode<TRoot, TResult> { HasCompiledMethod: false }
            ? DispatchInline(handler.Body, root, scope.Bind(handler.Parameter, failure), context)
            : ExecuteLambdaAsync(handler, failure, root, scope, context);

    internal ValueTask<Result<TResult>> ExecuteConditionalAsync<TRoot, TResult>(
        ConditionalNode<TRoot, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => root.KeepAmbient(ConditionalAsync(node, root, scope, context));

    private static async ValueTask<Result<TResult>> ConditionalAsync<TRoot, TResult>(
        ConditionalNode<TRoot, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
    {
        var test = await context.Runtime.WalkAsync(node.Test, root, scope, context).ConfigureAwait(false);
        return test.IsOk
            ? await context
                .Runtime.WalkAsync(test.Value ? node.IfTrue : node.IfFalse, root, scope, context)
                .ConfigureAwait(false)
            : test.Error;
    }

    internal ValueTask<Result<TResult>> ExecuteSwitchAsync<TRoot, TTest, TResult>(
        SwitchNode<TRoot, TTest, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => root.KeepAmbient(SwitchAsync(node, root, scope, context));

    private static async ValueTask<Result<TResult>> SwitchAsync<TRoot, TTest, TResult>(
        SwitchNode<TRoot, TTest, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
    {
        var value = await context.Runtime.WalkAsync(node.Value, root, scope, context).ConfigureAwait(false);
        return value.IsOk
            ? await context.Runtime.WalkAsync(SelectCase(node, value.Value), root, scope, context).ConfigureAwait(false)
            : value.Error;
    }

    private static PlanNode<TRoot, TResult> SelectCase<TRoot, TTest, TResult>(
        SwitchNode<TRoot, TTest, TResult> node,
        TTest value)
    {
        foreach (var @case in node.Cases)
        {
            if (node.Comparison(value, @case.Test))
            {
                return @case.Body;
            }
        }

        return node.DefaultBody;
    }

    internal ValueTask<Result<TResult>> ExecuteLambdaAsync<TRoot, TArgument, TResult>(
        LambdaNode<TRoot, TArgument, TResult> node,
        TArgument argument,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => WalkAsync(node.Body, root, scope.Bind(node.Parameter, argument), context);

    internal ValueTask<Result<ImmutableArray<TResult>>> ExecuteForEachAsync<TRoot, TItem, TResult>(
        ForEachNode<TRoot, TItem, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => root.KeepAmbient(ForEachAsync(node, root, scope, context));

    private static async ValueTask<Result<ImmutableArray<TResult>>> ForEachAsync<TRoot, TItem, TResult>(
        ForEachNode<TRoot, TItem, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
    {
        var source = await context.Runtime.WalkAsync(node.Source, root, scope, context).ConfigureAwait(false);
        if (!source.IsOk)
        {
            return source.Error;
        }

        var values = source.Value;
        ArgumentNullException.ThrowIfNull(values, "source");

        using var items = values.GetEnumerator();
        if (!items.MoveNext())
        {
            return Flow.Ok(ImmutableArray<TResult>.Empty);
        }

        // Only the fluent Unit overload can discard its results.
        if (typeof(TResult) == typeof(Unit) && !node.CollectResults)
        {
            do
            {
                var result = await context
                    .Runtime.ExecuteLambdaAsync(node.Body, items.Current, root, scope, context)
                    .ConfigureAwait(false);
                if (!result.IsOk)
                {
                    return result.Error;
                }
            } while (items.MoveNext());

            return Flow.Ok(ImmutableArray<TResult>.Empty);
        }

        var results = ImmutableArray.CreateBuilder<TResult>();
        do
        {
            var result = await context
                .Runtime.ExecuteLambdaAsync(node.Body, items.Current, root, scope, context)
                .ConfigureAwait(false);
            if (!result.IsOk)
            {
                return result.Error;
            }

            results.Add(result.Value);
        } while (items.MoveNext());

        return Flow.Ok(results.Count == results.Capacity ? results.MoveToImmutable() : results.ToImmutable());
    }

    internal ValueTask<Result<TResult>> ExecuteMapAsync<TRoot, TSource, TResult>(
        MapNode<TRoot, TSource, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => root.KeepAmbient(MapAsync(node, root, scope, context));

    private static async ValueTask<Result<TResult>> MapAsync<TRoot, TSource, TResult>(
        MapNode<TRoot, TSource, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
    {
        var source = await context.Runtime.WalkAsync(node.Source, root, scope, context).ConfigureAwait(false);
        if (!source.IsOk)
        {
            return source.Error;
        }

        // A scalar selector finishes the source's outcome rather than admitting another step.
        return
            node.Selector.Body
                is OkNode<TRoot, TResult> { Expression: null, HasCompiledMethod: false }
                    or FailNode<TRoot, TResult> { HasCompiledMethod: false }
            ? await DispatchInline(node.Selector.Body, root, scope.Bind(node.Selector.Parameter, source.Value), context)
                .ConfigureAwait(false)
            : await context
                .Runtime.ExecuteLambdaAsync(node.Selector, source.Value, root, scope, context)
                .ConfigureAwait(false);
    }

    internal ValueTask<Result<TResult>> ExecuteOkAsync<TRoot, TResult>(
        OkNode<TRoot, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => node.Expression is { } expression ? WalkAsync(expression, root, scope, context) : new(Flow.Ok(node.Value!));
}
