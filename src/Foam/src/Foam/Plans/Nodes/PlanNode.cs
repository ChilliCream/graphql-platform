using System.Collections.Immutable;

namespace Foam;

/// <summary>
/// An immutable operation or lambda in a handwritten plan.
/// </summary>
public abstract class PlanNode
{
    private protected PlanNode(SourceLocation? location) => Location = location;

    /// <summary>
    /// The kind of this node.
    /// </summary>
    public abstract PlanNodeType NodeType { get; }

    /// <summary>
    /// The type represented by this node.
    /// </summary>
    public abstract Type Type { get; }

    /// <summary>
    /// The authored source location, when known.
    /// </summary>
    public SourceLocation? Location { get; }

    /// <summary>
    /// Indicates whether this node carries a compiled method that runs its subtree.
    /// </summary>
    public bool HasCompiledMethod => HasCompiledMethodCore;

    internal virtual bool HasCompiledMethodCore => false;

    internal virtual PlanNode WithoutCompiledMethod() => this;

    // The declared dependencies of the leaf whose plan has this root. Null for every other node.
    internal virtual CallContract? LeafContract => null;

    [ThreadStatic]
    private static HashSet<PlanNode>? s_linkedPlans;

    private int _synchronous;

    /// <summary>
    /// Whether every step that the node calls is written to finish without suspending. This does not change how a
    /// plan runs.
    /// </summary>
    public bool IsSynchronous
    {
        get
        {
            var cached = Volatile.Read(ref _synchronous);
            if (cached != 0)
            {
                return cached == 1;
            }

            var synchronous = ComputeIsSynchronous();
            Volatile.Write(ref _synchronous, synchronous ? 1 : 2);
            return synchronous;
        }
    }

    internal virtual Type? DiagnosticStepType => null;

    // The type of the request that the node runs for. Null for a node without one, such as a variable.
    internal virtual Type? RequestType => null;

    internal virtual bool ComputeIsSynchronous() => true;

    private protected static bool IsLinkedPlanSynchronous(PlanNode plan)
    {
        var active = s_linkedPlans ??= [with(ReferenceEqualityComparer.Instance)];
        if (!active.Add(plan))
        {
            // A recursive edge cannot prove that all reachable steps are synchronous.
            return false;
        }

        try
        {
            return plan.IsSynchronous;
        }
        finally
        {
            active.Remove(plan);
        }
    }

    internal abstract PlanNode Accept(PlanVisitor visitor);

    /// <summary>
    /// Executes in the supplied context, allowing suspension.
    /// Execution exceptions are reported through the returned task.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is null.</exception>
    [System.Diagnostics.StackTraceHidden]
    public static ValueTask<Result<TResult>> RunAsync<TRoot, TResult>(
        PlanNode<TRoot, TResult> node,
        TRoot root,
        StepContext context = default)
    {
        ArgumentNullException.ThrowIfNull(node);

        return context.Runtime.ExecuteAsync(node, root, context);
    }

    /// <summary>
    /// Creates a callasync node.
    /// </summary>
    /// <param name="create">The factory that constructs the called step.</param>
    /// <param name="parametersRead">The in-scope parameters read by the factory.</param>
    /// <param name="contract">The declared dependencies of the call.</param>
    /// <param name="declaredErrors">The declared errors of the call.</param>
    /// <param name="location">The source location of the call.</param>
    /// <param name="call">The number of the call, see <see cref="CallNode{TRoot,TStep,TResult}.CallNumber"/>.</param>
    /// <param name="isSynchronous">Whether the called step is written to finish without suspending.</param>
    public static CallNode<TRoot, TStep, TResult> CallAsync<TRoot, TStep, TResult>(
        StepFactory<TRoot, TStep> create,
        ImmutableArray<ParameterNode> parametersRead = default,
        CallContract? contract = null,
        ImmutableArray<Type> declaredErrors = default,
        SourceLocation? location = null,
        int call = 0,
        bool isSynchronous = false)
        where TStep : IStep<TResult>
        => new AsyncCallNode<TRoot, TStep, TResult>(
            create,
            parametersRead.IsDefault ? [] : parametersRead,
            contract,
            declaredErrors.IsDefault ? [] : declaredErrors,
            location,
            isSynchronous)
        {
            CallNumber = call
        };

    /// <summary>
    /// Creates a call node.
    /// </summary>
    public static CallNode<TRoot, TStep, TResult> Call<TRoot, TStep, TResult>(
        StepFactory<TRoot, TStep> create,
        Func<PlanNode<TStep, TResult>> plan,
        ImmutableArray<ParameterNode> parametersRead = default,
        CallContract? contract = null,
        ImmutableArray<Type> declaredErrors = default,
        SourceLocation? location = null,
        int call = 0)
        where TStep : IStep<TResult>
        => new CompositionCallNode<TRoot, TStep, TResult>(
            create,
            plan,
            parametersRead.IsDefault ? [] : parametersRead,
            contract,
            declaredErrors.IsDefault ? [] : declaredErrors,
            location)
        {
            CallNumber = call
        };

    /// <summary>
    /// Creates a linked wrapper call with a deferred child input. For generated code.
    /// </summary>
    /// <remarks>
    /// Foam emits this binding for a factory only when it knows the factory forwards its inputs
    /// in primary-constructor order.
    /// </remarks>
    /// <param name="create">The factory that reads the constructed wrapper.</param>
    /// <param name="plan">The shared plan of the wrapper.</param>
    /// <param name="childInput">The zero-based position of the child in the wrapper's primary constructor.</param>
    /// <param name="child">The parameter that receives the deferred child.</param>
    /// <param name="construction">The node that constructs the wrapper with that child.</param>
    /// <param name="parametersRead">The in-scope parameters read by the factory.</param>
    /// <param name="contract">The declared dependencies of the call.</param>
    /// <param name="declaredErrors">The declared errors of the call.</param>
    /// <param name="location">The source location of the call.</param>
    /// <param name="call">The number of the call, see <see cref="CallNode{TRoot,TStep,TResult}.CallNumber"/>.</param>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static CallNode<TRoot, TStep, TResult> CallWithChildArgument<TRoot, TStep, TResult>(
        StepFactory<TRoot, TStep> create,
        Func<PlanNode<TStep, TResult>> plan,
        int childInput,
        ParameterNode child,
        PlanNode construction,
        ImmutableArray<ParameterNode> parametersRead,
        CallContract contract,
        ImmutableArray<Type> declaredErrors,
        SourceLocation? location,
        int call = 0)
        where TStep : IStep<TResult>
        => new CompositionCallNode<TRoot, TStep, TResult>(
            create,
            plan,
            parametersRead,
            contract,
            declaredErrors,
            location)
        {
            ChildArgument = (childInput, child, construction),
            CallNumber = call
        };

    /// <summary>
    /// Creates a linked call that passes an enclosing child to the same input of the callee.
    /// For Foam wrapper implementations.
    /// </summary>
    /// <param name="create">The factory that passes the child unchanged to the linked step.</param>
    /// <param name="plan">The shared plan of the linked step.</param>
    /// <param name="childInput">The zero-based position of the forwarded child in both steps.</param>
    /// <param name="declaredErrors">The declared errors of the call.</param>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static CallNode<TRoot, TStep, TResult> CallForwardingChild<TRoot, TStep, TResult>(
        StepFactory<TRoot, TStep> create,
        Func<PlanNode<TStep, TResult>> plan,
        int childInput,
        ImmutableArray<Type> declaredErrors)
        where TStep : IStep<TResult>
        => new CompositionCallNode<TRoot, TStep, TResult>(
            create,
            plan,
            [],
            CallContract.Empty,
            declaredErrors,
            location: null)
        {
            ForwardedChildInput = childInput
        };

    /// <summary>
    /// Creates a composition call whose callee is this exact plan and may read the caller's variables.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="plan"/> is null.</exception>
    public static CallNode<TRoot, TStep, TResult> Call<TRoot, TStep, TResult>(
        StepFactory<TRoot, TStep> create,
        PlanNode<TStep, TResult> plan,
        ImmutableArray<ParameterNode> parametersRead = default,
        CallContract? contract = null,
        ImmutableArray<Type> declaredErrors = default,
        SourceLocation? location = null,
        int call = 0)
        where TStep : IStep<TResult>
    {
        ArgumentNullException.ThrowIfNull(plan);

        return new CompositionCallNode<TRoot, TStep, TResult>(
            create,
            plan,
            parametersRead.IsDefault ? [] : parametersRead,
            contract,
            declaredErrors.IsDefault ? [] : declaredErrors,
            location)
        {
            CallNumber = call
        };
    }

    /// <summary>
    /// Describes a leaf's operation as one call.
    /// </summary>
    /// <param name="invoke">Runs the operation of the step.</param>
    /// <param name="contract">The declared dependencies of the step.</param>
    /// <param name="declaredErrors">The declared errors of the step.</param>
    /// <param name="location">The source location of the operation.</param>
    /// <param name="isSynchronous">Whether the step is written to finish without suspending.</param>
    public static CallNode<TRoot, TRoot, TResult> LeafAsync<TRoot, TResult>(
        LeafOperation<TRoot, ValueTask<Result<TResult>>> invoke,
        CallContract contract,
        ImmutableArray<Type> declaredErrors,
        SourceLocation? location = null,
        bool isSynchronous = false)
        where TRoot : IStep<TResult>
        => new AsyncLeafCallNode<TRoot, TResult>(invoke, contract, declaredErrors, location, isSynchronous);

    /// <summary>
    /// Creates a invoke node.
    /// </summary>
    public static InvokeNode<TRoot, TResult> Invoke<TRoot, TResult>(
        PlanNode<TRoot, TResult> child,
        SourceLocation? location = null)
        => new(child, location);

    /// <summary>
    /// Creates a then node.
    /// </summary>
    public static ThenNode<TRoot, TSource, TResult> Then<TRoot, TSource, TResult>(
        PlanNode<TRoot, TSource> source,
        LambdaNode<TRoot, TSource, TResult> continuation,
        SourceLocation? location = null)
        => new(source, continuation, location);

    /// <summary>
    /// Creates a do node.
    /// </summary>
    public static DoNode<TRoot, TSource, TAction> Do<TRoot, TSource, TAction>(
        PlanNode<TRoot, TSource> source,
        LambdaNode<TRoot, TSource, TAction> action,
        SourceLocation? location = null)
        => new(source, action, location);

    /// <summary>
    /// Creates a map node.
    /// </summary>
    public static MapNode<TRoot, TSource, TResult> Map<TRoot, TSource, TResult>(
        PlanNode<TRoot, TSource> source,
        LambdaNode<TRoot, TSource, TResult> selector,
        SourceLocation? location = null)
        => new(source, selector, location);

    /// <summary>
    /// Creates an or-else node.
    /// </summary>
    public static OrElseNode<TRoot, TResult> OrElse<TRoot, TResult>(
        PlanNode<TRoot, TResult> source,
        LambdaNode<TRoot, Failure, TResult> handler,
        SourceLocation? location = null)
        => new(source, handler, location);

    /// <summary>
    /// Creates a ok node.
    /// </summary>
    public static OkNode<TRoot, TResult> Ok<TRoot, TResult>(TResult value, SourceLocation? location = null)
        => new(value, location);

    /// <summary>
    /// Creates a ok node.
    /// </summary>
    public static OkNode<TRoot, TResult> Ok<TRoot, TResult>(
        PlanNode<TRoot, TResult> expression,
        SourceLocation? location = null)
        => new(expression, location);

    /// <summary>
    /// Creates a node that computes a successful value and declares the variables its function reads.
    /// </summary>
    public static OkNode<TRoot, TResult> Ok<TRoot, TResult>(
        ScopeFunction<TRoot, TResult> compute,
        SourceLocation? location = null,
        ImmutableArray<ParameterNode> parametersRead = default)
        => new(compute, parametersRead.IsDefault ? [] : parametersRead, location);

    /// <summary>
    /// Creates a node that computes a failure and declares the variables its function reads.
    /// </summary>
    public static FailNode<TRoot, TResult> Fail<TRoot, TResult>(
        ScopeFunction<TRoot, Failure> computeError,
        SourceLocation? location = null,
        ImmutableArray<ParameterNode> parametersRead = default)
        => new(computeError, parametersRead.IsDefault ? [] : parametersRead, location);

    /// <summary>
    /// Creates a finally node.
    /// </summary>
    public static FinallyNode<TRoot, TResult> Finally<TRoot, TResult>(
        PlanNode<TRoot, TResult> body,
        PlanNode<TRoot, Unit> cleanup,
        SourceLocation? location = null)
        => new(body, cleanup, location);

    /// <summary>
    /// Creates a node that runs a body for each item in source order.
    /// </summary>
    public static ForEachNode<TRoot, TItem, TResult> ForEach<TRoot, TItem, TResult>(
        PlanNode<TRoot, IEnumerable<TItem>> source,
        LambdaNode<TRoot, TItem, TResult> body,
        SourceLocation? location = null)
        => new(source, body, location);

    /// <summary>
    /// Creates a node that runs a body for each item with overlapping execution.
    /// </summary>
    /// <param name="source">The operation that supplies the items.</param>
    /// <param name="body">The plan fragment executed for each item.</param>
    /// <param name="maxDegreeOfParallelism">
    /// The operation that supplies the most items that run at once; -1 means
    /// <see cref="Environment.ProcessorCount"/>. Null means -1.
    /// </param>
    /// <param name="collectResults">Whether to keep the results of the items. If not, the value is empty.</param>
    /// <param name="location">The source location of the node.</param>
    public static ParallelForEachNode<TRoot, TItem, TResult> ParallelForEach<TRoot, TItem, TResult>(
        PlanNode<TRoot, IEnumerable<TItem>> source,
        LambdaNode<TRoot, TItem, TResult> body,
        PlanNode<TRoot, int>? maxDegreeOfParallelism = null,
        bool collectResults = true,
        SourceLocation? location = null)
        => new(source, body, maxDegreeOfParallelism ?? Ok<TRoot, int>(-1), collectResults, location);

    /// <summary>Creates a node that runs 2 branches concurrently.</summary>
    public static WhenAllNode<TRoot, TFirst, TSecond> WhenAll<TRoot, TFirst, TSecond>(
        PlanNode<TRoot, TFirst> first,
        PlanNode<TRoot, TSecond> second,
        SourceLocation? location = null)
        => new(first, second, location);

    /// <summary>Creates a node that runs 3 branches concurrently.</summary>
    public static WhenAllNode<TRoot, TFirst, TSecond, TThird> WhenAll<TRoot, TFirst, TSecond, TThird>(
        PlanNode<TRoot, TFirst> first,
        PlanNode<TRoot, TSecond> second,
        PlanNode<TRoot, TThird> third,
        SourceLocation? location = null)
        => new(first, second, third, location);

    /// <summary>Creates a node that runs 4 branches concurrently.</summary>
    public static WhenAllNode<TRoot, TFirst, TSecond, TThird, TFourth> WhenAll<TRoot, TFirst, TSecond, TThird, TFourth>(
        PlanNode<TRoot, TFirst> first,
        PlanNode<TRoot, TSecond> second,
        PlanNode<TRoot, TThird> third,
        PlanNode<TRoot, TFourth> fourth,
        SourceLocation? location = null)
        => new(first, second, third, fourth, location);

    /// <summary>
    /// Creates a using node.
    /// </summary>
    public static UsingNode<TRoot, TResource, TResult> Using<TRoot, TResource, TResult>(
        PlanNode<TRoot, TResource> acquire,
        LambdaNode<TRoot, TResource, TResult> body,
        LambdaNode<TRoot, TResource, Unit> release,
        SourceLocation? location = null)
        => new(acquire, body, release, location);

    /// <summary>
    /// Creates a provide node.
    /// </summary>
    public static ProvideNode<TRoot, TResource, TResult> Provide<TRoot, TResource, TResult>(
        PlanNode<TRoot, TResource> resource,
        PlanNode<TRoot, TResult> body,
        SourceLocation? location = null)
        where TResource : notnull
        => new(resource, body, location);

    /// <summary>
    /// Creates a using node.
    /// </summary>
    public static UsingNode<TRoot, TResource, TResult> Using<TRoot, TResource, TResult>(
        PlanNode<TRoot, TResource> acquire,
        LambdaNode<TRoot, TResource, TResult> body,
        SourceLocation? location = null)
    {
        var resource = body.Parameter;
        return Using(
            acquire,
            body,
            Lambda(
                resource,
                CallAsync<TRoot, DisposeResource<TResource>, Unit>(
                    (ref _, scope) => new(scope.Get(resource)),
                    [resource],
                    contract: CallContract.Empty,
                    location: location)),
            location);
    }

    /// <summary>
    /// Provides a cancellation token and declares the variables read by the function that translates cancellation.
    /// </summary>
    public static ProvideNode<TRoot, CancellationToken, TResult> Provide<TRoot, TResult>(
        PlanNode<TRoot, CancellationToken> resource,
        PlanNode<TRoot, TResult> body,
        ScopeFunction<TRoot, Failure> onCancellation,
        SourceLocation? location = null,
        ImmutableArray<ParameterNode> parametersRead = default)
        => new(resource, body, location, onCancellation, parametersRead);

    /// <summary>
    /// Creates a variable with a distinct identity for use in a lambda.
    /// </summary>
    public static ParameterNode<TValue> Parameter<TValue>(string name, SourceLocation? location = null)
        => new(name, location);

    /// <summary>
    /// Creates a conditional node.
    /// </summary>
    public static ConditionalNode<TRoot, TResult> Conditional<TRoot, TResult>(
        PlanNode<TRoot, bool> test,
        PlanNode<TRoot, TResult> ifTrue,
        PlanNode<TRoot, TResult> ifFalse,
        SourceLocation? location = null)
        => new(test, ifTrue, ifFalse, location);

    /// <summary>
    /// Creates a switch node.
    /// </summary>
    public static SwitchNode<TRoot, TTest, TResult> Switch<TRoot, TTest, TResult>(
        PlanNode<TRoot, TTest> value,
        ImmutableArray<SwitchCase<TRoot, TTest, TResult>> cases,
        PlanNode<TRoot, TResult> defaultBody,
        Func<TTest, TTest, bool> comparison,
        SourceLocation? location = null)
        => new(value, cases, defaultBody, comparison, location);

    /// <summary>
    /// Creates a lambda node.
    /// </summary>
    public static LambdaNode<TRoot, TArgument, TResult> Lambda<TRoot, TArgument, TResult>(
        ParameterNode<TArgument> parameter,
        PlanNode<TRoot, TResult> body,
        SourceLocation? location = null)
        => new(parameter, body, location);

    /// <summary>
    /// Creates a case node.
    /// </summary>
    public static SwitchCase<TRoot, TTest, TResult> Case<TRoot, TTest, TResult>(
        TTest test,
        PlanNode<TRoot, TResult> body)
        => new(test, body);

    /// <summary>
    /// Creates an asynchronous call to a shared plan that may call back into the caller.
    /// The callee plan is not resolved when determining whether the call is synchronous.
    /// </summary>
    public static CallNode<TRoot, TStep, TResult> CallRecursive<TRoot, TStep, TResult>(
        StepFactory<TRoot, TStep> create,
        Func<PlanNode<TStep, TResult>> plan,
        ImmutableArray<ParameterNode> parametersRead = default,
        CallContract? contract = null,
        ImmutableArray<Type> declaredErrors = default,
        SourceLocation? location = null,
        int call = 0)
        where TStep : IStep<TResult>
        => new RecursiveCallNode<TRoot, TStep, TResult>(
            create,
            plan,
            parametersRead.IsDefault ? [] : parametersRead,
            contract,
            declaredErrors.IsDefault ? [] : declaredErrors,
            location)
        {
            CallNumber = call
        };

    /// <summary>
    /// Creates a node that runs every branch in written order and collects their declared failures.
    /// </summary>
    public static ValidateNode<TRoot, TValues> Validate<TRoot, TValues>(
        ImmutableArray<ValidateBranch<TRoot, TValues>> branches,
        SourceLocation? location = null)
        => new(branches, location);

    /// <summary>
    /// Creates a <c>Validate</c> branch that stores the successful value of its body.
    /// </summary>
    public static ValidateBranch<TRoot, TValues, T> ValidateBranch<TRoot, TValues, T>(
        PlanNode<TRoot, T> body,
        SetValue<TValues, T> set)
        => new(body, set);
}
