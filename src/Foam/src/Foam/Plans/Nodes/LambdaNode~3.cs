namespace Foam;

/// <summary>
/// A plan fragment with one additional value in scope.
/// </summary>
public sealed class LambdaNode<TRoot, TArgument, TResult> : PlanNode
{
    internal LambdaNode(ParameterNode<TArgument> parameter, PlanNode<TRoot, TResult> body, SourceLocation? location)
        : base(location)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        ArgumentNullException.ThrowIfNull(body);

        Parameter = parameter;
        Body = body;
    }

    /// <summary>
    /// The kind of this node.
    /// </summary>
    public override PlanNodeType NodeType => PlanNodeType.Lambda;

    /// <summary>
    /// The type represented by this node.
    /// </summary>
    public override Type Type => Body.Type;

    internal override bool ComputeIsSynchronous() => Body.IsSynchronous;

    /// <summary>
    /// The parameter introduced by this node.
    /// </summary>
    public ParameterNode<TArgument> Parameter { get; }

    /// <summary>
    /// The plan fragment executed by this node.
    /// </summary>
    public PlanNode<TRoot, TResult> Body { get; }

    /// <summary>
    /// Returns this instance if the supplied values are unchanged; otherwise returns a copy.
    /// </summary>
    public LambdaNode<TRoot, TArgument, TResult> Update(
        ParameterNode<TArgument> parameter,
        PlanNode<TRoot, TResult> body)
        => ReferenceEquals(parameter, Parameter) && ReferenceEquals(body, Body) ? this : new(parameter, body, Location);

    internal override PlanNode Accept(PlanVisitor visitor) => visitor.VisitLambda(this);
}
