using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Foam;

// What a runtime runs in place of its calls. The handler of a call is composed once, when the call first runs. A call
// is known by its composition, its step type and its number, a walked call also by its location.
internal sealed class StepHandlers(ImmutableArray<StepListener> listeners, ImmutableArray<StepReplacement> replacements)
{
    // Guards the composition, so CanHandle is never called concurrently. Known calls take no lock.
    private readonly Lock _gate = new();
    private readonly ConcurrentDictionary<Type, PlanNode> _plans = new();

    // Hash buckets, always a power of two. Many compositions can call one step, so the table grows with the calls.
    private Entry?[] _entries = new Entry?[256];
    private int _count;

    // The handler of a call that compiled code makes, or null when the step runs itself. It only finds the handler and
    // does not run the step: a method between the composition and the entry of the step costs 72 bytes when it waits.
    // The location is not a parameter here: with it, compositions without a listener run measurably slower.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public StepHandler<T, TStep>? Find<T, TStep>(TStep step, Type? caller, int number)
        where TStep : IStep<T>
        => Find<T, TStep>(step, caller, number, location: null, runsOriginal: false);

    // No replacement applies to a call that runs the original step. Listeners see it.
    public StepHandler<T, TStep>? Find<T, TStep>(
        TStep step,
        Type? caller,
        int number,
        SourceLocation? location,
        bool runsOriginal)
        where TStep : IStep<T>
    {
        var stepType = typeof(TStep).IsValueType ? typeof(TStep) : step.GetType();

        // Without replacements every call runs the original, so the two kinds of calls share an entry.
        var call = new Call(stepType, caller, number, location, runsOriginal && !replacements.IsEmpty);
        return (Get<T, TStep>(call) ?? Add<T, TStep>(call, step)).Handler;
    }

    // Not inlined: as a part of CallAsync it makes the calls of a runtime without a listener slower.
    [MethodImpl(MethodImplOptions.NoInlining)]
    [StackTraceHidden]
    public static ValueTask<Result<T>> RunAsync<T, TStep>(
        StepHandler<T, TStep> handler,
        TStep step,
        StepContext context)
        where TStep : IStep<T>
        => handler(new(step, context));

    // A compiled method passes no locations. They are read from the plan of the composition, which the runtime meets
    // before the composition makes its first call. No other plan is kept: a plan built at run time must stay
    // collectable, and its walk passes the locations.
    public void AddPlan<T>(IExecutablePlan<T> plan)
    {
        if (!listeners.IsEmpty
            && plan.CallLocations is { } root
            && _plans.TryAdd(root.RequestType!, root))
        {
            ForgetCalls(root.RequestType!);
        }
    }

    private static ref Entry? GetFirst(Entry?[] entries, in Call call) => ref entries[call.Hash & (entries.Length - 1)];

    private Entry<T, TStep>? Get<T, TStep>(in Call call) where TStep : IStep<T>
    {
        for (var entry = GetFirst(_entries, call); entry is not null; entry = entry.Next)
        {
            if (entry.Call.IsSame(call) && entry is Entry<T, TStep> known)
            {
                return known;
            }
        }

        return null;
    }

    private Entry<T, TStep> Add<T, TStep>(Call call, TStep step) where TStep : IStep<T>
    {
        lock (_gate)
        {
            if (Get<T, TStep>(call) is { } known)
            {
                return known;
            }

            StepHandler<T, TStep>? handler;
            try
            {
                handler = Compose<T, TStep>(call, step);
            }
            catch (Exception exception)
            {
                // CanHandle threw. This call ends with its exception, and the next run asks again.
                return new(call, next: null, [StackTraceHidden] (in _) => StepRuntime.Faulted<T>(exception));
            }

            if (_count == _entries.Length)
            {
                Grow();
            }

            ref var first = ref GetFirst(_entries, call);
            var entry = new Entry<T, TStep>(call, first, handler);
            Volatile.Write(ref first, entry);
            _count++;
            return entry;
        }
    }

    // Readers take no lock and keep the array they started with, so its entries are copied and not relinked.
    private void Grow()
    {
        var entries = new Entry?[_entries.Length * 2];
        foreach (var first in _entries)
        {
            for (var entry = first; entry is not null; entry = entry.Next)
            {
                ref var target = ref GetFirst(entries, entry.Call);
                target = entry.WithNext(target);
            }
        }

        Volatile.Write(ref _entries, entries);
    }

    // Calls that ran before the runtime knew the plan of their composition were composed without a location. The next
    // run composes them again. A reader that still has the old array runs the call without a location once more.
    private void ForgetCalls(Type caller)
    {
        lock (_gate)
        {
            var entries = new Entry?[_entries.Length];
            var count = 0;
            foreach (var first in _entries)
            {
                for (var entry = first; entry is not null; entry = entry.Next)
                {
                    if (entry.Call.Caller != caller)
                    {
                        ref var target = ref GetFirst(entries, entry.Call);
                        target = entry.WithNext(target);
                        count++;
                    }
                }
            }

            if (count != _count)
            {
                _count = count;
                Volatile.Write(ref _entries, entries);
            }
        }
    }

    private StepHandler<T, TStep>? Compose<T, TStep>(Call call, TStep step) where TStep : IStep<T>
    {
        if (step is IUnobservedStep)
        {
            // Listeners are not asked about the step, but about the calls that it makes as a composition.
            if (!listeners.IsEmpty && step.Plan is IExecutablePlan<T> composition)
            {
                AddPlan(composition);
            }

            return null;
        }

        var handler = call.RunsOriginal ? null : Replace<T, TStep>(call);
        return listeners.IsEmpty ? handler : Observe(call, step, handler);
    }

    private StepHandler<T, TStep>? Replace<T, TStep>(Call call) where TStep : IStep<T>
    {
        foreach (var replacement in replacements)
        {
            if (replacement.Matches(call.StepType, call.Caller, call.Number)
                && replacement is IStepReplacement<T> typed)
            {
                var runtime = new StepRuntime(this, call.StepType);
                return [StackTraceHidden]
                (in replaced) => typed.RunAsync(replaced.Step, replaced.Context.WithRuntime(runtime));
            }
        }

        return null;
    }

    // The first listener is outermost: it starts first and ends last.
    private StepHandler<T, TStep>? Observe<T, TStep>(Call call, TStep step, StepHandler<T, TStep>? handler)
        where TStep : IStep<T>
    {
        var plan = step.Plan as IExecutablePlan<T>;
        if (plan is not null)
        {
            AddPlan(plan);
        }

        var info = new StepInfo(
            call.StepType,
            call.Location ?? FindLocation(call),
            plan?.RootNode.IsSynchronous ?? false);
        foreach (var listener in listeners.Where(listener => listener.CanHandle(info)).Reverse())
        {
            var inner = handler ?? ([StackTraceHidden] static (in observed) => observed.RunAsync());
            handler = [StackTraceHidden] (in observed) => StepRuntime.ObserveAsync(listener, info, inner, observed);
        }

        return handler;
    }

    private SourceLocation? FindLocation(Call call)
        => call.Caller is { } caller && _plans.TryGetValue(caller, out var composition)
            ? new CallLocationVisitor(call.StepType, call.Number).Find(composition)
            : null;

    private readonly record struct Call(
        Type StepType,
        Type? Caller,
        int Number,
        SourceLocation? Location,
        bool RunsOriginal)
    {
        public int Hash
            => RuntimeHelpers.GetHashCode(StepType)
            ^ ((Caller is null ? 0 : RuntimeHelpers.GetHashCode(Caller)) * 31 + Number);

        // The generated equality compares each part through a comparer, which is measurably slower. This runs for
        // every call of a runtime with listeners or replacements.
        public bool IsSame(in Call other)
            => ReferenceEquals(StepType, other.StepType)
            && ReferenceEquals(Caller, other.Caller)
            && Number == other.Number
            && RunsOriginal == other.RunsOriginal
            && Location == other.Location;
    }

    private abstract class Entry(Call call, Entry? next)
    {
        public Call Call { get; } = call;

        public Entry? Next { get; } = next;

        public abstract Entry WithNext(Entry? next);
    }

    private sealed class Entry<T, TStep>(Call call, Entry? next, StepHandler<T, TStep>? handler) : Entry(call, next)
        where TStep : IStep<T>
    {
        public StepHandler<T, TStep>? Handler { get; } = handler;

        public override Entry WithNext(Entry? next) => new Entry<T, TStep>(Call, next, Handler);
    }
}
