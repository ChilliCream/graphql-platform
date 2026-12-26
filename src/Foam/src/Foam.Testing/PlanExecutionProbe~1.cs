namespace Foam.Testing;

/// <summary>
/// Supplies the request, context and observations for one run of a plan comparison.
/// </summary>
/// <typeparam name="TRoot">The type of the plan's request.</typeparam>
/// <param name="request">The request passed to the runtime.</param>
/// <param name="context">The context passed to the runtime.</param>
public sealed class PlanExecutionProbe<TRoot>(TRoot request, StepContext context)
{
    /// <summary>
    /// Gets the request passed to the runtime.
    /// </summary>
    public TRoot Request { get; } = request;

    /// <summary>
    /// Gets the context passed to the runtime.
    /// </summary>
    public StepContext Context { get; } = context;

    /// <summary>
    /// Gets a callback that snapshots an ordered trace of construction, calls, cleanup and ambient values seen by steps.
    /// </summary>
    public Func<IEnumerable<string>>? EventSnapshot { get; init; }

    /// <summary>
    /// Gets a callback that snapshots caller ambient state. Return a value with structural equality.
    /// </summary>
    public Func<object?>? CallerAmbientSnapshot { get; init; }

    /// <summary>
    /// Gets a callback that drives a returned task, for example by releasing a suspended leaf.
    /// </summary>
    public Action<Task>? TaskDriver { get; init; }

    /// <summary>
    /// Gets whether to compare task completion at return. Set this only when timing is controlled by a gate
    /// or the plan cannot suspend. A task driver alone does not make a thread-pool continuation deterministic.
    /// </summary>
    public bool CompareCompletionAtReturn { get; init; }

    /// <summary>
    /// Gets a callback that identifies an exception relative to this run, for example by recognizing the exact
    /// instance thrown by a step. If both runs return no identity, reference equality is required. This also applies
    /// to nested exceptions; use distinct identities for distinct sources.
    /// </summary>
    public Func<Exception, string?>? ExceptionIdentity { get; init; }

    /// <summary>
    /// Gets a callback that identifies a success value or a failure payload (including a cleanup's body failure)
    /// relative to this run. Recognize exact instances when the probe owns them. Without an identity in either run,
    /// comparison uses value equality, which works for scalars and equivalent objects created separately per run.
    /// </summary>
    public Func<object, string?>? ValueIdentity { get; init; }
}
