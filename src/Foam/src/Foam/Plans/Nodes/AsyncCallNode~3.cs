using System.Collections.Immutable;
using System.Diagnostics;

namespace Foam;

internal sealed class AsyncCallNode<TRoot, TStep, TResult>(
    StepFactory<TRoot, TStep> create,
    ImmutableArray<ParameterNode> parametersRead,
    CallContract? contract,
    ImmutableArray<Type> declaredErrors,
    SourceLocation? location,
    bool isSynchronous) : CallNode<TRoot, TStep, TResult>(create, parametersRead, contract, declaredErrors, location)
    where TStep : IStep<TResult>
{
    internal override bool ComputeIsSynchronous() => isSynchronous;

    [StackTraceHidden]
    internal override ValueTask<Result<TResult>> DispatchAsync(RootHolder<TRoot> root, Scope scope, StepContext context)
        => context.Runtime.ExecuteCallAsync(this, root, scope, context);
}
