namespace Foam.Testing;

/// <summary>
/// Rewrites and inspects plans for tests without changing their shared definitions.
/// </summary>
public static class PlanExtensions
{
    /// <summary>
    /// Returns a plan that always walks its nodes without changing the original plan.
    /// </summary>
    public static Plan<TRoot, TResult> WithoutCompiledMethods<TRoot, TResult>(this Plan<TRoot, TResult> plan)
        where TRoot : IStep<TResult>
    {
        ArgumentNullException.ThrowIfNull(plan);

        return plan.RewriteWithoutCompiledMethods();
    }

    /// <summary>
    /// Replaces selected calls with a failure carrying the error's declared type tag.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The selector matches no call, or a selected call does not declare the error tag.
    /// </exception>
    public static Plan<TRoot, TResult> FailStep<TRoot, TResult, TError>(
        this Plan<TRoot, TResult> plan,
        Func<CallSite, bool> select,
        TError error)
        where TRoot : IStep<TResult>
        where TError : notnull
        => plan.FailStep(new StepSelector(select), error);

    /// <summary>
    /// Injects a declared failure into calls selected by step type.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The plan has no matching or potentially matching call, or a matching call does not declare the error tag.
    /// For a runtime match, the error tag is checked during execution.
    /// </exception>
    public static Plan<TRoot, TResult> FailStep<TRoot, TResult, TError>(
        this Plan<TRoot, TResult> plan,
        StepSelector select,
        TError error)
        where TRoot : IStep<TResult>
        where TError : notnull
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(select);
        ArgumentNullException.ThrowIfNull(error);

        return new FailStepVisitor(select, Flow.Error(error)).Rewrite(plan);
    }

    /// <summary>
    /// Replaces selected calls with a successful result, without executing those steps.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The selector matches no call, or the value type differs from a selected call's result type.
    /// </exception>
    public static Plan<TRoot, TResult> ReplaceStep<TRoot, TResult, TValue>(
        this Plan<TRoot, TResult> plan,
        Func<CallSite, bool> select,
        TValue value)
        where TRoot : IStep<TResult>
        => plan.ReplaceStep(new StepSelector(select), value);

    /// <summary>
    /// Substitutes a successful result for calls selected by step type, without executing those steps.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The plan has no matching or potentially matching call, or the value type differs from a matching or
    /// potentially matching call's result type. Both checks occur during rewriting.
    /// </exception>
    public static Plan<TRoot, TResult> ReplaceStep<TRoot, TResult, TValue>(
        this Plan<TRoot, TResult> plan,
        StepSelector select,
        TValue value)
        where TRoot : IStep<TResult>
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(select);

        return new ReplaceStepVisitor<TValue>(select, value).Rewrite(plan);
    }

    /// <summary>
    /// Records the inputs of calls reached when the rewritten plan runs. Apply selection rewrites before recording;
    /// in the rewritten plan, a recorded synchronous leaf has an adapter step type.
    /// </summary>
    public static Plan<TRoot, TResult> RecordCalls<TRoot, TResult>(this Plan<TRoot, TResult> plan, out CallLog log)
        where TRoot : IStep<TResult>
    {
        ArgumentNullException.ThrowIfNull(plan);

        log = new CallLog();
        return plan.Rewrite(new RecordCallsVisitor(log));
    }

    /// <summary>
    /// Makes selected calls wait asynchronously before executing, until the gate is released or the run is canceled.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The selector matches no call.
    /// </exception>
    public static Plan<TRoot, TResult> SuspendStep<TRoot, TResult>(
        this Plan<TRoot, TResult> plan,
        Func<CallSite, bool> select,
        out StepGate gate)
        where TRoot : IStep<TResult>
        => plan.SuspendStep(new StepSelector(select), out gate);

    /// <summary>
    /// Makes calls selected by step type wait before executing, until the gate is released or the run is canceled.
    /// </summary>
    /// <remarks>
    /// If no matching call is reached, <see cref="StepGate.Entered"/> does not complete. Use a timeout when awaiting it.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// The plan has no matching or potentially matching call.
    /// </exception>
    public static Plan<TRoot, TResult> SuspendStep<TRoot, TResult>(
        this Plan<TRoot, TResult> plan,
        StepSelector select,
        out StepGate gate)
        where TRoot : IStep<TResult>
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(select);

        gate = new StepGate();
        return new SuspendStepVisitor(select, gate).Rewrite(plan);
    }

    /// <summary>
    /// Prints the tree without running it. Source paths are omitted so the text can be used in snapshots.
    /// </summary>
    public static string ToText<TRoot, TResult>(this Plan<TRoot, TResult> plan) where TRoot : IStep<TResult>
    {
        ArgumentNullException.ThrowIfNull(plan);

        return new PlanTextVisitor().ToText(plan.Root);
    }
}
