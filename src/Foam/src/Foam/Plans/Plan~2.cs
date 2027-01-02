using System.ComponentModel;
using System.Diagnostics;

namespace Foam;

/// <summary>
/// An immutable executable definition of a generated step.
/// </summary>
public sealed class Plan<TRoot, TResult> : IPlan<TResult>, IExecutablePlan<TResult> where TRoot : IStep<TResult>
{
    private readonly bool _hasPrivateCalls;

    /// <summary>
    /// Creates a plan from its root node.
    /// </summary>
    /// <exception cref="InvalidOperationException">The root reads a variable that has no enclosing binding.</exception>
    public Plan(PlanNode<TRoot, TResult> root)
    {
        ArgumentNullException.ThrowIfNull(root);

        var visitor = new UnboundReadsVisitor();
        var reads = visitor.GetReads(root);
        if (!reads.IsEmpty)
        {
            throw ThrowHelper.UnboundVariables(root, reads);
        }
        _hasPrivateCalls = visitor.HasPrivateCalls;
        Root = root;
    }

    /// <summary>
    /// The root of the executable tree.
    /// </summary>
    public PlanNode<TRoot, TResult> Root { get; }

    /// <summary>
    /// Sets the operation that owns the plan of a generated private method.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void SetPrivateCaller<TOperation>() => PlanCaller<TRoot>.Type = typeof(TOperation);

    /// <summary>
    /// Whether the hidden <c>RunAsync</c> of the step runs this plan. The runtime then calls it
    /// instead of walking the nodes, so a compiled method runs. Generated steps and the composed steps of the Foam
    /// package set it, except the plans of <c>Using</c> and of a generated leaf with an <c>async</c>
    /// <c>Execute</c> that returns its result and is compiled without runtime async, which the runtime walks; a plan
    /// made by a rewrite does not have it either. A handwritten step that sets it implements
    /// <see cref="IStep{T}.RunAsync"/> itself.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool IsRunByStepEntry { get; init; }

    /// <summary>
    /// Whether the <c>RunAsync</c> of the step is generated for a synchronous <c>Execute</c>. It is no async method: it
    /// throws directly, and its caller sees the AsyncLocal values that the step writes. The runtime keeps both from
    /// code that hands it the step.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool HasSynchronousEntry { get; init; }

    [StackTraceHidden]
    ValueTask<Result<TResult>> IPlan<TResult>.ExecuteAsync(
        StepRuntime runtime,
        IStep<TResult> step,
        StepContext context)
        => runtime.ExecuteAsync(this, (TRoot)step, context);

    PlanNode IExecutablePlan<TResult>.RootNode => Root;

    PlanNode? IExecutablePlan<TResult>.CallLocations => GetCallLocations();

    private PlanNode? AuthoredCallLocations { get; init; }

    private PlanNode? GetCallLocations()
    {
        if (PlanCaller<TRoot>.Type != typeof(TRoot))
        {
            return null;
        }

        // A walked operation can still link compiled private bodies, whose locations belong to the authored plan.
        return AuthoredCallLocations ?? (Root.HasCompiledMethod || IsRunByStepEntry && _hasPrivateCalls ? Root : null);
    }

    [StackTraceHidden]
    ValueTask<Result<TResult>> IExecutablePlan<TResult>.ExecuteAdmittedAsync(IStep<TResult> step, StepContext context)
        => context.Runtime.ExecuteAsync(Root, (TRoot)step, context, admitted: true);

    [StackTraceHidden]
    ValueTask<Result<TResult>> IExecutablePlan<TResult>.RunAsync(IStep<TResult> step, StepContext context)
        => context.Runtime.RunAsync(this, (TRoot)step, context);

    /// <summary>
    /// Checks the service registrations declared by this plan and its callees without resolving the services.
    /// </summary>
    /// <remarks>
    /// For handwritten plans with shared subtrees, validation time and memory can grow with the number
    /// of paths through those subtrees, not just the number of distinct nodes. The number of paths
    /// can grow exponentially with the depth of sharing.
    /// <para>
    /// Factory coverage relies on Foam's generated-code marker: do not write
    /// <c>[GeneratedCode("Foam", "1")]</c> by hand on a factory, because validation protects
    /// against mistakes, not false statements about what a factory does.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is null.</exception>
    public PlanValidationResult Validate(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        return ServiceValidationVisitor.Validate(Root, services);
    }

    /// <summary>
    /// Returns a new plan by visiting the root and sharing unchanged nodes with this plan.
    /// </summary>
    public Plan<TRoot, TResult> Rewrite(PlanVisitor visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);

        return new(visitor.VisitAndConvert(Root))
        {
            AuthoredCallLocations = AuthoredCallLocations ?? (_hasPrivateCalls ? GetCallLocations() : null)
        };
    }

    /// <summary>
    /// Returns a plan that always walks its nodes, including linked compositions.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public Plan<TRoot, TResult> RewriteWithoutCompiledMethods() => new(new RemoveCompiledMethodsVisitor().Strip(Root));

    /// <summary>
    /// Replaces the specified node instance wherever it occurs in this plan.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The node is a variable, is not reachable from the root, or the replacement has an incompatible type.
    /// </exception>
    public Plan<TRoot, TResult> Replace(PlanNode node, PlanNode replacement)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(replacement);

        if (node is ParameterNode variable)
        {
            throw ThrowHelper.CannotReplaceVariable(variable);
        }

        var visitor = new ReplaceNodeVisitor(node, replacement);
        var plan = Rewrite(visitor);
        return visitor.Found ? plan : throw ThrowHelper.ReplacementTargetNotFound(node);
    }

    /// <summary>
    /// Replaces calls to the exact step type.
    /// The converter receives the authored step each time a replaced call runs.
    /// </summary>
    public Plan<TRoot, TResult> ReplaceAsync<TStep, TReplacement, TValue>(Func<TStep, TReplacement> convert)
        where TStep : IStep<TValue>
        where TReplacement : IStep<TValue>
    {
        ArgumentNullException.ThrowIfNull(convert);

        return Rewrite(new ReplaceAsyncCallVisitor<TStep, TReplacement, TValue>(convert));
    }
}
