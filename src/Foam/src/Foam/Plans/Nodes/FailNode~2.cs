using System.Collections.Immutable;
using System.Diagnostics;

namespace Foam;

/// <summary>
/// Computes a declared failure in the current scope.
/// </summary>
public sealed class FailNode<TRoot, TResult> : PlanNode<TRoot, TResult>
{
    internal FailNode(
        ScopeFunction<TRoot, Failure> computeError,
        ImmutableArray<ParameterNode> parametersRead,
        SourceLocation? location) : base(location)
    {
        ArgumentNullException.ThrowIfNull(computeError);
        ThrowHelper.ValidateItems(parametersRead, nameof(parametersRead), this);

        ComputeError = computeError;
        ParametersRead = parametersRead;
    }

    /// <summary>
    /// The kind of this node.
    /// </summary>
    public override PlanNodeType NodeType => PlanNodeType.Fail;

    /// <summary>
    /// The function that computes the failure.
    /// </summary>
    public ScopeFunction<TRoot, Failure> ComputeError { get; }

    /// <summary>
    /// The variables read by the function that computes the failure.
    /// </summary>
    public ImmutableArray<ParameterNode> ParametersRead { get; }

    /// <summary>
    /// Returns this instance if the failure function and its variable reads are unchanged; otherwise returns a copy.
    /// </summary>
    public FailNode<TRoot, TResult> Update(
        ScopeFunction<TRoot, Failure> computeError,
        ImmutableArray<ParameterNode> parametersRead)
        => ReferenceEquals(computeError, ComputeError)
        && !parametersRead.IsDefault
        && parametersRead.AsSpan().SequenceEqual(ParametersRead.AsSpan())
            ? this
            : new(computeError, parametersRead, Location);

    internal override PlanNode Accept(PlanVisitor visitor) => visitor.VisitFail(this);

    [StackTraceHidden]
    internal override ValueTask<Result<TResult>> DispatchAsync(RootHolder<TRoot> root, Scope scope, StepContext context)
        => new(ComputeError(ref root.Value, scope));
}
