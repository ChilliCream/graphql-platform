using System.Collections.Immutable;

namespace Foam;

/// <summary>
/// Builds one step from the caller's root and scope. Composition calls link the callee's plan.
/// </summary>
public abstract class CallNode<TRoot, TStep, TResult> : PlanNode<TRoot, TResult> where TStep : IStep<TResult>
{
    private static readonly bool s_isPrivateComposition;

    static CallNode()
    {
        s_isPrivateComposition = DiagnosticTypeName.IsPrivateComposition(typeof(TStep));
        if (s_isPrivateComposition)
        {
            PlanCaller<TStep>.Type = PlanCaller<TRoot>.Type;
        }
    }

    private protected CallNode(
        StepFactory<TRoot, TStep> create,
        ImmutableArray<ParameterNode> parametersRead,
        CallContract? contract,
        ImmutableArray<Type> declaredErrors,
        SourceLocation? location) : base(location)
    {
        ArgumentNullException.ThrowIfNull(create);
        ThrowHelper.ValidateItems(parametersRead, nameof(parametersRead), this);
        ThrowHelper.ValidateItems(declaredErrors, nameof(declaredErrors), this);

        Create = create;
        ParametersRead = parametersRead;
        Contract = contract;
        DeclaredErrors = declaredErrors;
    }

    /// <summary>
    /// The kind of this node.
    /// </summary>
    public sealed override PlanNodeType NodeType => PlanNodeType.Call;

    /// <summary>
    /// The function that constructs the called step.
    /// </summary>
    public StepFactory<TRoot, TStep> Create { get; }

    /// <summary>
    /// The in-scope parameters read by the call factory.
    /// </summary>
    public ImmutableArray<ParameterNode> ParametersRead { get; }

    /// <summary>
    /// The declared dependencies of the called step, when known.
    /// </summary>
    public CallContract? Contract { get; }

    /// <summary>
    /// The declared error tags of the called step.
    /// </summary>
    public ImmutableArray<Type> DeclaredErrors { get; }

    /// <summary>
    /// The callee's plan for a composition call; otherwise null.
    /// </summary>
    public virtual PlanNode<TStep, TResult>? Plan => null;

    /// <summary>
    /// The number of this call among the calls of the same step in the composition, starting at 1, in the order in
    /// which they are written. It is 0 when the plan does not know it, as for a call whose step type only the run
    /// shows.
    /// </summary>
    public int CallNumber { get; internal init; }

    /// <summary>
    /// Returns this instance if the supplied values are unchanged; otherwise returns a copy.
    /// </summary>
    public CallNode<TRoot, TStep, TResult> Update(PlanNode<TStep, TResult> plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        return ReferenceEquals(plan, Plan)
            ? this
            : new CompositionCallNode<TRoot, TStep, TResult>(
                Create,
                plan,
                ParametersRead,
                Contract,
                DeclaredErrors,
                Location)
            {
                ChildArgument = ChildArgument,
                ForwardedChildInput = ForwardedChildInput,
                CallNumber = CallNumber
            };
    }

    /// <summary>
    /// Returns this instance if the factory and its variable reads are unchanged; otherwise returns a copy
    /// that keeps the callee link without resolving it. Valid only for a composition call.
    /// </summary>
    /// <exception cref="InvalidOperationException">This is not a composition call.</exception>
    public CallNode<TRoot, TStep, TResult> Update(
        StepFactory<TRoot, TStep> create,
        ImmutableArray<ParameterNode> parametersRead)
    {
        var unchanged =
            ReferenceEquals(create, Create)
            && !parametersRead.IsDefault
            && parametersRead.AsSpan().SequenceEqual(ParametersRead.AsSpan());
        return this switch
        {
            CompositionCallNode<TRoot, TStep, TResult> composition => unchanged
                ? this
                : new CompositionCallNode<TRoot, TStep, TResult>(composition, create, parametersRead),
            RecursiveCallNode<TRoot, TStep, TResult> recursive => unchanged
                ? this
                : new RecursiveCallNode<TRoot, TStep, TResult>(recursive, create, parametersRead),
            _ => throw ThrowHelper.CompositionCallRequired(this)
        };
    }

    internal bool IsPrivateComposition => s_isPrivateComposition;

    internal (int Index, ParameterNode Child, PlanNode Construction)? ChildArgument { get; init; }

    internal int ForwardedChildInput { get; init; } = -1;

    // The type of the called step, or null when only the run shows it: the runtime gets the step as an interface
    // or an abstract type, and the plan records no other.
    internal Type? KnownStepType => Contract?.StepType ?? (typeof(TStep).IsAbstract ? null : typeof(TStep));

    // The location that a listener sees. A call that runs a step input of this plan has none, unless the input has
    // a step type.
    internal SourceLocation? RunLocation
        => KnownStepType is null && Contract is { DispatchedChildInput: >= 0 } ? null : Location;

    internal sealed override Type DiagnosticStepType => typeof(TStep);

    internal sealed override PlanNode Accept(PlanVisitor visitor) => visitor.VisitCall(this);
}
