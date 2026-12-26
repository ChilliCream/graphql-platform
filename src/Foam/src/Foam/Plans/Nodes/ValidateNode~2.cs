using System.Collections.Immutable;
using System.Diagnostics;

namespace Foam;

/// <summary>
/// Runs every branch in written order and collects their declared failures.
/// </summary>
public sealed class ValidateNode<TRoot, TValues> : PlanNode<TRoot, TValues>
{
    internal ValidateNode(ImmutableArray<ValidateBranch<TRoot, TValues>> branches, SourceLocation? location)
        : base(location)
    {
        ThrowHelper.ValidateItems(branches, nameof(branches), this);
        if (branches.IsEmpty)
        {
            throw new ArgumentException("Supply at least one branch.", nameof(branches));
        }

        Branches = branches;
    }

    /// <summary>
    /// The kind of this node.
    /// </summary>
    public override PlanNodeType NodeType => PlanNodeType.Validate;

    internal override bool ComputeIsSynchronous() => Branches.All(static branch => branch.Body.IsSynchronous);

    /// <summary>
    /// The branches in written order.
    /// </summary>
    public ImmutableArray<ValidateBranch<TRoot, TValues>> Branches { get; }

    /// <summary>
    /// Returns this instance if the supplied values are unchanged; otherwise returns a copy.
    /// </summary>
    /// <exception cref="ArgumentException">The number of branches differs.</exception>
    public ValidateNode<TRoot, TValues> Update(ImmutableArray<ValidateBranch<TRoot, TValues>> branches)
    {
        if (!branches.IsDefault)
        {
            if (branches.AsSpan().SequenceEqual(Branches.AsSpan()))
            {
                return this;
            }

            if (branches.Length != Branches.Length)
            {
                throw new ArgumentException(
                    $"Supply {Branches.Length} branches, one for each value of the node.",
                    nameof(branches));
            }
        }

        return new(branches, Location);
    }

    internal override PlanNode Accept(PlanVisitor visitor) => visitor.VisitValidate(this);

    [StackTraceHidden]
    internal override ValueTask<Result<TValues>> DispatchAsync(RootHolder<TRoot> root, Scope scope, StepContext context)
        => context.Runtime.ExecuteValidateAsync(this, root, scope, context);
}
