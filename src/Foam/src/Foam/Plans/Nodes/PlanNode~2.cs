using System.ComponentModel;

namespace Foam;

/// <summary>
/// An executable plan operation typed on its root, lexical scope, and result.
/// </summary>
public abstract class PlanNode<TRoot, TResult> : PlanNode
{
    private protected PlanNode(SourceLocation? location) : base(location) { }

    /// <summary>
    /// The type represented by this node.
    /// </summary>
    public sealed override Type Type => typeof(TResult);

    internal AsyncCompiledMethod<TRoot, TResult>? CompiledAsync { get; private set; }

    internal virtual LeafOperation<TRoot, ValueTask<Result<TResult>>>? AsyncLeafOperation => null;

    internal sealed override Type RequestType => typeof(TRoot);

    internal sealed override bool HasCompiledMethodCore => CompiledAsync is not null;

    /// <summary>
    /// Returns a copy of this node that runs the supplied method.
    /// The method must perform its own cancellation checks.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="method"/> is null.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public PlanNode<TRoot, TResult> WithCompiledAsync(AsyncCompiledMethod<TRoot, TResult> method)
    {
        ArgumentNullException.ThrowIfNull(method);

        var copy = (PlanNode<TRoot, TResult>)MemberwiseClone();
        copy.CompiledAsync = method;
        return copy;
    }

    internal sealed override PlanNode WithoutCompiledMethod()
    {
        if (!HasCompiledMethod)
        {
            return this;
        }

        var copy = (PlanNode<TRoot, TResult>)MemberwiseClone();
        copy.CompiledAsync = null;
        return copy;
    }

    internal override Type? DiagnosticStepType
        => typeof(IStep<TResult>).IsAssignableFrom(typeof(TRoot)) ? typeof(TRoot) : null;

    internal abstract ValueTask<Result<TResult>> DispatchAsync(
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context);
}
