namespace Foam;

/// <summary>
/// Observes the steps it selects. Register listeners when the runtime is created:
/// <c>new StepRuntime(listener)</c>, or, in an application with a container,
/// <c>services.AddFoam().AddDiagnosticEventListener&lt;T&gt;()</c>.
/// </summary>
/// <remarks>
/// <para>
/// The runtime asks <see cref="CanHandle"/> once for each call site, when it first prepares the plan, and runs
/// only the selected calls through <see cref="Execute"/>. A plan without a selected call runs as it does
/// without listeners. A composition above a selected call walks its plan instead of running its compiled
/// method, so its frame is missing from stack traces and <see cref="AsyncLocal{T}"/> values can read
/// differently after a suspension. Only runs through the runtime are observed, such as a
/// <see cref="StepExecutor"/> run and <c>context.InvokeAsync</c>: a step that calls <c>RunAsync</c> on another
/// step itself, or code that runs a bare <see cref="PlanNode"/>, may not be observed.
/// </para>
/// <para>
/// A composition with a call whose step type its plan does not know, such as a step input of unknown origin
/// or a step built with <c>new</c>, walks its plan as soon as any listener is registered, because only the run
/// shows which step it is. <see cref="CanHandle"/> is asked at such a call when it runs, once for each step
/// type that arrives there.
/// </para>
/// <para>
/// An observed step that is written by hand, runs through its own <c>RunAsync</c> or its own
/// <see cref="IPlan{T}"/>, writes an <see cref="AsyncLocal{T}"/> value and returns a task that is not complete
/// loses that write: the next step does not read it. Observing does not change the writes of a step that
/// completes at once, unless the application suppressed the flow of the execution context. An observed
/// hand-written step can also end differently when it fails: what its entry throws right away arrives through
/// the task, and a task that faults with an <see cref="OperationCanceledException"/>, at once or later, ends
/// canceled.
/// </para>
/// <para>
/// <see cref="CanHandle"/> is never called concurrently. <see cref="Execute"/> and the outcome methods are
/// called concurrently. An exception that a listener throws is not caught: it ends the step like an
/// exception of the step itself, and open scopes are disposed. Several listeners on one step nest in
/// registration order, so the first starts first and ends last.
/// </para>
/// </remarks>
public abstract class StepListener
{
    /// <summary>
    /// A scope that does nothing when it is disposed.
    /// </summary>
    protected static IDisposable EmptyScope { get; } = new NoScope();

    /// <summary>
    /// Selects the steps that this listener observes.
    /// </summary>
    /// <param name="step">The call that may be observed.</param>
    /// <returns>True to observe the step.</returns>
    public abstract bool CanHandle(StepInfo step);

    /// <summary>
    /// Starts to observe a selected step. For a call whose step type the plan records, this is before the step is
    /// constructed. For any other step it is after, and an exception from its construction is not reported. Then
    /// at most one outcome method is called, and the returned scope is disposed when the step has ended. A step
    /// that succeeds has no outcome method.
    /// </summary>
    /// <param name="step">The selected call.</param>
    /// <returns>The scope of this execution of the step.</returns>
    public virtual IDisposable Execute(StepInfo step) => EmptyScope;

    /// <summary>
    /// The step returned a declared error.
    /// </summary>
    /// <param name="step">The selected call.</param>
    /// <param name="failure">The declared error.</param>
    public virtual void StepError(StepInfo step, Failure failure) { }

    /// <summary>
    /// The step threw an exception other than its own cancellation.
    /// </summary>
    /// <param name="step">The selected call.</param>
    /// <param name="exception">The exception that the step threw.</param>
    public virtual void StepError(StepInfo step, Exception exception) { }

    /// <summary>
    /// The step was canceled: it threw an <see cref="OperationCanceledException"/> while its token was canceled.
    /// </summary>
    /// <param name="step">The selected call.</param>
    public virtual void StepCanceled(StepInfo step) { }

    private sealed class NoScope : IDisposable
    {
        public void Dispose() { }
    }
}
