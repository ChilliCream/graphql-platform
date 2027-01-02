using System.Collections;
using System.Collections.Immutable;

namespace Foam.Testing;

/// <summary>
/// Compares a plan with the same plan run without its compiled methods, or with a rewritten plan.
/// </summary>
/// <remarks>
/// Exception comparison covers type, identity (or probe identity), <see cref="Exception.Message"/>,
/// cancellation token properties (whether it is the request token and whether it can be canceled),
/// inner exceptions, and cleanup body exceptions and failures. Aggregate members are compared in order.
/// Of <see cref="Exception.Data"/>, only string values at <c>foam.code</c>, <c>foam.docs</c>, <c>foam.step</c>
/// and <c>foam.location</c> are compared. A missing or non-string value counts as absent. Other entries,
/// stack traces and exception properties such as <see cref="Exception.HelpLink"/> are not compared.
/// </remarks>
public static class PlanParity
{
    /// <summary>
    /// Compares a plan with its stripped form, including exception delivery and terminal task status.
    /// </summary>
    /// <remarks>
    /// RunAsync restores the caller's execution context. This check cannot observe plan-induced differences in caller
    /// ambient state; record what the steps see in the event trace.
    /// </remarks>
    /// <typeparam name="TRoot">The root step type.</typeparam>
    /// <typeparam name="TResult">The plan's success value type.</typeparam>
    /// <param name="plan">The original plan.</param>
    /// <param name="createProbe">A factory that supplies equivalent, independently usable probes.</param>
    /// <exception cref="ArgumentNullException"><paramref name="plan"/> or <paramref name="createProbe"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The stripped root still has a compiled method.</exception>
    public static ValueTask<PlanParityReport> CompareAsync<TRoot, TResult>(
        Plan<TRoot, TResult> plan,
        Func<PlanExecutionProbe<TRoot>> createProbe)
        where TRoot : IStep<TResult>
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(createProbe);

        return CompareAsync(plan, Strip(plan), createProbe);
    }

    /// <summary>
    /// Compares an original plan with another plan, for example one with a step replaced.
    /// </summary>
    /// <remarks>As with the stripped-plan comparison, caller ambient writes cannot be observed through RunAsync.</remarks>
    /// <typeparam name="TRoot">The root step type.</typeparam>
    /// <typeparam name="TResult">The plan's success value type.</typeparam>
    /// <param name="plan">The original plan.</param>
    /// <param name="other">The plan to compare against the original.</param>
    /// <param name="createProbe">A factory that supplies equivalent, independently usable probes.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static async ValueTask<PlanParityReport> CompareAsync<TRoot, TResult>(
        Plan<TRoot, TResult> plan,
        Plan<TRoot, TResult> other,
        Func<PlanExecutionProbe<TRoot>> createProbe)
        where TRoot : IStep<TResult>
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(other);
        ArgumentNullException.ThrowIfNull(createProbe);

        var first = await ObserveAsync(plan, createProbe).ConfigureAwait(false);
        var second = await ObserveAsync(other, createProbe).ConfigureAwait(false);
        return CompareObservations(plan.Root.HasCompiledMethod, first, second);
    }

    private static Plan<TRoot, TResult> Strip<TRoot, TResult>(Plan<TRoot, TResult> plan) where TRoot : IStep<TResult>
    {
        var stripped = plan.WithoutCompiledMethods();
        if (stripped.Root.HasCompiledMethod)
        {
            throw ThrowHelper.StrippedRootStillCompiled();
        }
        return stripped;
    }

    private static async ValueTask<Observation<TResult>> ObserveAsync<TRoot, TResult>(
        Plan<TRoot, TResult> plan,
        Func<PlanExecutionProbe<TRoot>> createProbe)
        where TRoot : IStep<TResult>
    {
        var probe = createProbe();
        ValueTask<Result<TResult>> pending;
        try
        {
            pending = probe.Context.Runtime.RunAsync(plan, probe.Request, probe.Context);
        }
        catch (Exception exception)
        {
            return Snapshot<TRoot, TResult>(
                probe,
                default,
                exception,
                threwDirectly: true,
                probe.CallerAmbientSnapshot?.Invoke());
        }

        var completedAtReturn = probe.CompareCompletionAtReturn ? pending.IsCompleted : (bool?)null;
        var ambientAtReturn = probe.CallerAmbientSnapshot?.Invoke();
        var task = pending.AsTask();
        probe.TaskDriver?.Invoke(task);
        Result<TResult> result = default;
        Exception? error = null;
        try
        {
            result = await task.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            error = exception;
        }

        return Snapshot(probe, result, error, threwDirectly: false, ambientAtReturn) with
        {
            CallerAmbientAfterAwait = probe.CallerAmbientSnapshot?.Invoke(),
            CompletedAtReturn = completedAtReturn,
            Status = task.Status
        };
    }

    private static Observation<TResult> Snapshot<TRoot, TResult>(
        PlanExecutionProbe<TRoot> probe,
        Result<TResult> result,
        Exception? error,
        bool threwDirectly,
        object? callerAmbient)
        => new(
            result,
            error,
            probe.ExceptionIdentity,
            probe.ValueIdentity,
            probe.Context.CancellationToken,
            threwDirectly,
            callerAmbient,
            probe.EventSnapshot?.Invoke().ToImmutableArray() ?? []);

    private static PlanParityReport CompareObservations<TResult>(
        bool hasCompiledRoot,
        Observation<TResult> original,
        Observation<TResult> other)
    {
        var differences = ImmutableArray.CreateBuilder<PlanParityDifference>();
        if (original.ThrewDirectly != other.ThrewDirectly)
        {
            differences.Add(
                new("Delivery", FormatDelivery(original.ThrewDirectly), FormatDelivery(other.ThrewDirectly)));
        }

        if (original.Status is not null && other.Status is not null)
        {
            Compare("Task status", original.Status, other.Status);
            Compare("Task completed at return", original.CompletedAtReturn, other.CompletedAtReturn);
            Compare("Caller ambient after await", original.CallerAmbientAfterAwait, other.CallerAmbientAfterAwait);
        }

        Compare("Caller ambient", original.CallerAmbientAtReturn, other.CallerAmbientAtReturn);
        if (!original.Events.SequenceEqual(other.Events, StringComparer.Ordinal))
        {
            differences.Add(
                new("Events", $"[{string.Join(", ", original.Events)}]", $"[{string.Join(", ", other.Events)}]"));
        }

        if (original.Error is not null && other.Error is not null)
        {
            CompareExceptions("Exception", original.Error, other.Error);
        }
        else if (original.Error is not null
            || other.Error is not null
            || original.Result.IsOk != other.Result.IsOk)
        {
            Compare("Outcome", Describe(original), Describe(other));
        }
        else if (original.Result.IsOk)
        {
            CompareValue("Success value", original.Result.Value, other.Result.Value);
        }
        else
        {
            CompareFailure("Failure", original.Result.Error, other.Result.Error);
        }

        return new(hasCompiledRoot, differences.ToImmutable());

        void CompareExceptions(string path, Exception? first, Exception? second)
        {
            if (first is null || second is null || first.GetType() != second.GetType())
            {
                Compare(path + ".Type", first?.GetType(), second?.GetType());
                return;
            }

            var firstId = original.ExceptionIdentity?.Invoke(first);
            var secondId = other.ExceptionIdentity?.Invoke(second);
            if (firstId is not null || secondId is not null ? firstId != secondId : !ReferenceEquals(first, second))
            {
                differences.Add(
                    new(
                        path + ".Instance",
                        firstId ?? FoamTestingResources.PlanParity_CompareExceptions_OriginalInstance,
                        secondId ?? FoamTestingResources.PlanParity_CompareExceptions_OtherInstance));
            }

            Compare(path + ".Message", first.Message, second.Message);
            foreach (var key in (ReadOnlySpan<string>)["foam.code", "foam.docs", "foam.step", "foam.location"])
            {
                Compare($"{path}.Data[{key}]", first.Data[key] as string, second.Data[key] as string);
            }

            if (first is OperationCanceledException a && second is OperationCanceledException b)
            {
                Compare(
                    path + ".CancellationToken (is request, can cancel)",
                    (a.CancellationToken == original.RequestToken, a.CancellationToken.CanBeCanceled),
                    (b.CancellationToken == other.RequestToken, b.CancellationToken.CanBeCanceled));
            }

            if (first is AggregateException left && second is AggregateException right)
            {
                // The first aggregate entry is also InnerException; compare it only once.
                Compare(path + ".InnerExceptions.Count", left.InnerExceptions.Count, right.InnerExceptions.Count);
                for (var i = 0; i < Math.Min(left.InnerExceptions.Count, right.InnerExceptions.Count); i++)
                {
                    CompareExceptions(
                        $"{path}.InnerExceptions[{i}]",
                        left.InnerExceptions[i],
                        right.InnerExceptions[i]);
                }
            }
            else
            {
                CompareExceptions(path + ".InnerException", first.InnerException, second.InnerException);
            }

            if (first is CleanupException leftCleanup
                && second is CleanupException rightCleanup)
            {
                CompareExceptions(path + ".BodyException", leftCleanup.BodyException, rightCleanup.BodyException);
                if (leftCleanup.BodyFailure is { } leftFailure
                    && rightCleanup.BodyFailure is { } rightFailure)
                {
                    CompareFailure(path + ".BodyFailure", leftFailure, rightFailure);
                }
                else
                {
                    Compare(
                        path + ".BodyFailure present",
                        leftCleanup.BodyFailure.HasValue,
                        rightCleanup.BodyFailure.HasValue);
                }
            }
        }

        void CompareFailure(string path, Failure first, Failure second)
        {
            Compare(path + " tag", first.Type, second.Type);
            CompareValue(path + " payload", first.Value, second.Value);
        }

        void CompareValue<T>(string path, T first, T second)
        {
            var firstId = first is not null ? original.ValueIdentity?.Invoke(first) : null;
            var secondId = second is not null ? other.ValueIdentity?.Invoke(second) : null;
            if (firstId is not null || secondId is not null)
            {
                Compare(path + " instance", firstId, secondId);
            }
            else
            {
                Compare(path, first, second);
            }
        }

        void Compare<T>(string path, T first, T second)
        {
            if (EqualityComparer<T>.Default.Equals(first, second))
            {
                return;
            }

            var firstArray = AsImmutableArray(first);
            var secondArray = AsImmutableArray(second);
            if (firstArray is not null
                && secondArray is not null
                && firstArray.GetType() == secondArray.GetType()
                && firstArray.Equals(secondArray, ImmutableArrayElementComparer.Instance))
            {
                return;
            }

            differences.Add(
                new(
                    path,
                    firstArray is null ? first?.ToString() : FormatImmutableArray(firstArray),
                    secondArray is null ? second?.ToString() : FormatImmutableArray(secondArray)));
        }

        static string Describe(Observation<TResult> observation)
            => observation.Error?.GetType().ToString()
            ?? (
                observation.Result.IsOk
                    ? FoamTestingResources.PlanParity_Describe_Success
                    : FoamTestingResources.PlanParity_Describe_Failure);

        static string FormatDelivery(bool threwDirectly)
            => threwDirectly
                ? FoamTestingResources.PlanParity_FormatDelivery_DirectThrow
                : FoamTestingResources.PlanParity_FormatDelivery_Task;
    }

    private static IStructuralEquatable? AsImmutableArray<T>(T value)
    {
        if (value is not IStructuralEquatable array)
        {
            return null;
        }

        var type = array.GetType();
        return type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ImmutableArray<>) ? array : null;
    }

    private static string FormatImmutableArray(IStructuralEquatable array)
    {
        var items = (ICollection)array;
        try
        {
            // The boxed collection exposes the uninitialized state by throwing from Count.
            _ = items.Count;
        }
        catch (InvalidOperationException)
        {
            return FoamTestingResources.PlanParity_FormatImmutableArray_Default;
        }

        return $"[{string.Join(", ", items.Cast<object?>().Select(static item =>
            AsImmutableArray(item) is { } inner ? FormatImmutableArray(inner) : item?.ToString()))}]";
    }

    private sealed class ImmutableArrayElementComparer : IEqualityComparer
    {
        public static ImmutableArrayElementComparer Instance { get; } = new();

        bool IEqualityComparer.Equals(object? x, object? y)
            => object.Equals(x, y)
            || (
                AsImmutableArray(x) is { } first
                && AsImmutableArray(y) is { } second
                && first.GetType() == second.GetType()
                && first.Equals(second, this));

        int IEqualityComparer.GetHashCode(object obj)
            => AsImmutableArray(obj) is { } array ? array.GetHashCode(this) : obj.GetHashCode();
    }

    private sealed record Observation<TResult>(
        Result<TResult> Result,
        Exception? Error,
        Func<Exception, string?>? ExceptionIdentity,
        Func<object, string?>? ValueIdentity,
        CancellationToken RequestToken,
        bool ThrewDirectly,
        object? CallerAmbientAtReturn,
        ImmutableArray<string> Events)
    {
        public object? CallerAmbientAfterAwait { get; init; }

        public bool? CompletedAtReturn { get; init; }

        public TaskStatus? Status { get; init; }
    }
}
