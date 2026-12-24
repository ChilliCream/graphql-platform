using System.Collections.Immutable;
using System.Diagnostics;

namespace Foam;

/// <summary>
/// Makes a resource visible within the body.
/// </summary>
public sealed class ProvideNode<TRoot, TResource, TResult> : PlanNode<TRoot, TResult> where TResource : notnull
{
    internal ProvideNode(
        PlanNode<TRoot, TResource> resource,
        PlanNode<TRoot, TResult> body,
        SourceLocation? location,
        ScopeFunction<TRoot, Failure>? onCancellation = null,
        ImmutableArray<ParameterNode> parametersRead = default) : base(location)
    {
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(body);

        Resource = resource;
        Body = body;
        OnCancellation = onCancellation;
        ParametersRead = parametersRead.IsDefault ? [] : parametersRead;
        ThrowHelper.ValidateItems(ParametersRead, nameof(parametersRead), this);
    }

    internal ScopeFunction<TRoot, Failure>? OnCancellation { get; }

    internal ImmutableArray<ParameterNode> ParametersRead { get; }

    /// <summary>
    /// The kind of this node.
    /// </summary>
    public override PlanNodeType NodeType => PlanNodeType.Provide;

    internal override bool ComputeIsSynchronous()
        => OnCancellation is null && Resource.IsSynchronous && Body.IsSynchronous;

    /// <summary>
    /// The computation that supplies the scoped resource.
    /// </summary>
    public PlanNode<TRoot, TResource> Resource { get; }

    /// <summary>
    /// The plan fragment executed by this node.
    /// </summary>
    public PlanNode<TRoot, TResult> Body { get; }

    /// <summary>
    /// Returns this instance if the supplied values are unchanged; otherwise returns a copy.
    /// </summary>
    public ProvideNode<TRoot, TResource, TResult> Update(
        PlanNode<TRoot, TResource> resource,
        PlanNode<TRoot, TResult> body)
        => ReferenceEquals(resource, Resource) && ReferenceEquals(body, Body)
            ? this
            : new(resource, body, Location, OnCancellation, ParametersRead);

    internal override PlanNode Accept(PlanVisitor visitor) => visitor.VisitProvide(this);

    [StackTraceHidden]
    internal override ValueTask<Result<TResult>> DispatchAsync(RootHolder<TRoot> root, Scope scope, StepContext context)
        => context.Runtime.ExecuteProvideAsync(this, root, scope, context);
}
