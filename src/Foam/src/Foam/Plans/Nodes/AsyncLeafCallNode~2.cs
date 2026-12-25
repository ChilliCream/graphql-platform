using System.Collections.Immutable;
using System.Diagnostics;

namespace Foam;

internal sealed class AsyncLeafCallNode<TRoot, TResult> : CallNode<TRoot, TRoot, TResult> where TRoot : IStep<TResult>
{
    private readonly LeafOperation<TRoot, ValueTask<Result<TResult>>> _invoke;
    private readonly bool _isSynchronous;

    internal AsyncLeafCallNode(
        LeafOperation<TRoot, ValueTask<Result<TResult>>> invoke,
        CallContract contract,
        ImmutableArray<Type> declaredErrors,
        SourceLocation? location,
        bool isSynchronous) : base(static (ref TRoot root, Scope _) => root, [], contract, declaredErrors, location)
    {
        ArgumentNullException.ThrowIfNull(invoke);

        _invoke = invoke;
        _isSynchronous = isSynchronous;
    }

    internal override LeafOperation<TRoot, ValueTask<Result<TResult>>> AsyncLeafOperation => _invoke;

    internal override bool ComputeIsSynchronous() => _isSynchronous;

    internal override CallContract? LeafContract => Contract;

    [StackTraceHidden]
    internal override ValueTask<Result<TResult>> DispatchAsync(RootHolder<TRoot> root, Scope scope, StepContext context)
        => _invoke(ref root.Value, context);
}
