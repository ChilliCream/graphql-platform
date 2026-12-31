using System.Runtime.CompilerServices;
using System.Threading.Tasks.Sources;
using static Foam.Flow;
namespace Foam.Tests.ExecutionExpectations;

internal enum ReadTiming { Inline, Suspended }

public enum ReadOutcome { Success, Rejected, Faulted, Canceled, ReturnsAfterCancellation }

internal enum LookupOutcome { Found, Missing, DerivedTag }

internal enum RecoveryOutcome { Recovered, Rejected }

internal sealed record Item(int Id);

internal record ItemMissing(int Id);

internal sealed record MissingDetail(int Id) : ItemMissing(Id);

internal sealed record RecoveryDenied(int Id);

internal sealed class ExecutionTrace
{
    public List<string> Calls { get; } = [];

    public AsyncLocal<int> Ambient { get; } = new();

    public Item Item { get; } = new(4);

    public MissingDetail Missing { get; } = new(4);

    public RecoveryDenied Denied { get; } = new(4);

    public InvalidOperationException ReadFault { get; } = new("Read failed.");

    public InvalidOperationException? SecondaryFault { get; init; }

    public ItemMissing? RecoveryInput { get; set; }

    public Action<int>? OnEvent { get; init; }

    public string? Identity(object value)
        => ReferenceEquals(value, Item) ? nameof(Item)
            : ReferenceEquals(value, Missing) ? nameof(Missing)
            : ReferenceEquals(value, Denied) ? nameof(Denied)
            : null;

    public int Build(string name, int value)
    {
        Record($"build {name}", value);
        if (name == "secondary" && SecondaryFault is { } fault)
        {
            throw fault;
        }

        return value;
    }

    public void Record(string name, int value)
    {
        Calls.Add($"{name}({value}):{Ambient.Value}");
        OnEvent?.Invoke(Calls.Count);
    }
}

internal sealed class ReadService(
    ExecutionTrace trace,
    CancellationTokenSource request,
    ReadTiming timing,
    ReadOutcome outcome) : IServiceProvider
{
    public ExecutionTrace Trace => trace;

    public ReadOutcome Outcome => outcome;

    public PendingRead? Pending { get; private set; }

    public OperationCanceledException? Cancellation { get; private set; }

    public object? GetService(Type serviceType) => serviceType == typeof(ReadService) ? this : null;

    public ValueTask<Result<Item>> ReadAsync(int id, CancellationToken cancellationToken)
    {
        Trace.Record("read", id);
        Trace.Ambient.Value = 7;
        if (outcome is ReadOutcome.Canceled or ReadOutcome.ReturnsAfterCancellation)
        {
            request.Cancel();
        }

        if (outcome == ReadOutcome.Canceled)
        {
            Cancellation = new OperationCanceledException("Read canceled.", cancellationToken);
        }

        var fault = outcome == ReadOutcome.Faulted ? trace.ReadFault : (Exception?)Cancellation;
        Result<Item> result = Ok(trace.Item);
        if (timing == ReadTiming.Suspended)
        {
            Pending = new PendingRead(result, fault);
            return Pending.Task;
        }

        return fault is null ? ValueTask.FromResult(result) : throw fault;
    }
}

internal sealed class PendingRead(Result<Item> result, Exception? fault) : IValueTaskSource<Result<Item>>
{
    private ManualResetValueTaskSourceCore<Result<Item>> _source;

    public int Registrations { get; private set; }

    public int Consumptions { get; private set; }

    public ValueTask<Result<Item>> Task => new(this, _source.Version);

    public void Complete()
    {
        if (fault is null)
        {
            _source.SetResult(result);
        }
        else
        {
            _source.SetException(fault);
        }
    }

    public ValueTaskSourceStatus GetStatus(short token) => _source.GetStatus(token);

    public void OnCompleted(
        Action<object?> continuation,
        object? state,
        short token,
        ValueTaskSourceOnCompletedFlags flags)
    {
        Registrations++;
        _source.OnCompleted(continuation, state, token, flags);
    }

    public Result<Item> GetResult(short token)
    {
        Consumptions++;
        return _source.GetResult(token);
    }
}

internal static partial class Parts
{
    [Step]
    internal readonly partial record struct ReadItem(int Id)
    {
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        private async ValueTask<Result<Item>> Execute(ReadService reads, CancellationToken cancellationToken)
        {
            var result = await reads.ReadAsync(Id, cancellationToken).ConfigureAwait(false);
            return Ok(result.Value);
        }
    }
}

internal sealed class SuppliedRead : IStep<Item>
{
    // A walked leaf keeps its ambient writes to itself. Compiled code calls RunAsync, so a walk must call it too.
    private static readonly Plan<SuppliedRead, Item> s_plan = new(
        PlanNode.LeafAsync<SuppliedRead, Item>(
            static (ref step, context) => step.Execute(context),
            CallContract.Empty,
            []))
    {
        IsRunByStepEntry = true
    };

    IPlan<Item> IStep<Item>.Plan => s_plan;

    ValueTask<Result<Item>> IStep<Item>.RunAsync(StepContext context) => Execute(context);

    private ValueTask<Result<Item>> Execute(StepContext context)
        => context.Get<ReadService>().ReadAsync(4, context.CancellationToken);
}

[Step]
internal sealed partial record FinishSuppliedRead(IStep<Item> Next, ExecutionTrace Trace)
{
    private IStep<Item> Execute() => Next.Then(value => Parts.FinishItem(Trace, value, value.Id));
}

internal static partial class Parts
{
    [Step]
    internal readonly partial record struct CheckItem(int Id)
    {
        private Result<Unit> Execute(ReadService reads)
        {
            reads.Trace.Record("check", Id);
            reads.Trace.Ambient.Value = 999;
            return reads.Outcome == ReadOutcome.Rejected ? Error<ItemMissing>(reads.Trace.Missing) : Ok();
        }
    }

    [Step]
    internal readonly partial record struct FinishItem(ExecutionTrace Trace, Item Item, int Id)
    {
        private Result<Item> Execute()
        {
            Trace.Record("finish", Id);
            return Ok(Item);
        }
    }

    [Step]
    internal sealed partial record CheckedRead(ExecutionTrace Trace)
    {
        private IStep<Item> Execute()
            => Parts.ReadItem(Trace.Build("read", 4)).Do(value => Parts.CheckItem(Trace.Build("check", value.Id)));
    }
}

[Step]
internal sealed partial record ReadWithMethods(ExecutionTrace Trace)
{
    private IStep<Item> Execute()
        => Parts.CheckedRead(Trace).Then(value => Parts.FinishItem(Trace, value, Trace.Build("finish", value.Id)));
}

[Step]
internal sealed partial record ReadWithQuery(ExecutionTrace Trace)
{
    private IStep<Item> Execute()
        => from value in Parts.CheckedRead(Trace)
           from result in Parts.FinishItem(Trace, value, Trace.Build("finish", value.Id))
           select result;
}

internal static partial class Parts
{
    [Step]
    internal readonly partial record struct LookupItem(ExecutionTrace Trace, int Id, LookupOutcome Outcome)
    {
        private Result<Item?> Execute()
        {
            Trace.Record("lookup", Id);
            if (Outcome == LookupOutcome.Found)
            {
                return Ok<Item?>(Trace.Item);
            }

            return Outcome == LookupOutcome.DerivedTag ? Error(Trace.Missing) : Error<ItemMissing>(Trace.Missing);
        }
    }

    [Step]
    internal readonly partial record struct RecoverItem(
        ExecutionTrace Trace,
        int Id,
        ItemMissing Missing,
        RecoveryOutcome Outcome)
    {
        private Result<Item?> Execute()
        {
            Trace.Record("recover", Id);
            Trace.RecoveryInput = Missing;
            return Outcome == RecoveryOutcome.Rejected ? Error(Trace.Denied) : Ok<Item?>(null);
        }
    }
}

[Step]
internal sealed partial record RecoverLookup(ExecutionTrace Trace, LookupOutcome Lookup, RecoveryOutcome Recovery)
{
    private IStep<Item?> Execute()
        => Parts
            .LookupItem(Trace, Trace.Build("primary", 4), Lookup)
            .OrElse(failure =>
                failure switch
                {
                    ItemMissing missing => Parts.RecoverItem(
                        Trace,
                        Trace.Build("recovery", missing.Id),
                        missing,
                        Recovery),
                    _ => failure
                }
            );
}

[Step]
internal sealed partial record EagerLookup(ExecutionTrace Trace, LookupOutcome Primary)
{
    private IStep<Item?> Execute()
        => Parts
            .LookupItem(Trace, Trace.Build("primary", 4), Primary)
            .Then(Parts.LookupItem(Trace, Trace.Build("secondary", 7), LookupOutcome.Found));
}

[Step]
internal sealed partial record ConditionalLookup(ExecutionTrace Trace, int Selected)
{
    private IStep<Item?> Execute()
        => Selected == 4
            ? Parts.LookupItem(Trace, Trace.Build("primary", 4), LookupOutcome.Found)
            : Parts.LookupItem(Trace, Trace.Build("secondary", 7), LookupOutcome.Found);
}

internal static partial class Parts
{
    [Step]
    internal readonly partial record struct SeedAmbient(ExecutionTrace Trace)
    {
        private Result<int> Execute()
        {
            Trace.Record("seed", 4);
            Trace.Ambient.Value = 7;
            return Ok(4);
        }
    }

    [Step]
    internal readonly partial record struct SetAmbient(ExecutionTrace Trace, int Input)
    {
        private Result<Unit> Execute()
        {
            Trace.Record("set", Input);
            Trace.Ambient.Value = 999;
            return Ok();
        }
    }

    [Step]
    internal readonly partial record struct ReadAmbient(ExecutionTrace Trace, int Input)
    {
        private Result<int> Execute()
        {
            Trace.Record("read", Input);
            return Ok(Trace.Ambient.Value);
        }
    }
}

[Step]
internal sealed partial record AmbientWithMethods(ExecutionTrace Trace)
{
    private IStep<int> Execute()
        => Parts
            .SeedAmbient(Trace)
            .Do(value => Parts.SetAmbient(Trace, value))
            .Then(value => Parts.ReadAmbient(Trace, value));
}

[Step]
internal sealed partial record AmbientWithQuery(ExecutionTrace Trace)
{
    private IStep<int> Execute()
        => from value in Parts.SeedAmbient(Trace)
           where Parts.SetAmbient(Trace, value)
           from result in Parts.ReadAmbient(Trace, value)
           select result;
}

internal static partial class Parts
{
    [Step]
    internal readonly partial record struct RecordValue(ExecutionTrace Trace, string Name, int Value)
    {
        private Result<int> Execute()
        {
            Trace.Record(Name, Value);
            return Ok(Value);
        }
    }

    [Step]
    internal readonly partial record struct SharedReceiver(ExecutionTrace Trace, VisitCounter Counter)
    {
        private IStep<int> Execute()
            => Parts
                .ReadShared(Trace, Counter)
                .Then(static read =>
                    Parts.RecordValue(read.Trace, "continue", read.Trace.Build("continue", read.Value))
                );
    }

    [Step]
    internal readonly partial record struct ReadShared(ExecutionTrace Trace, VisitCounter Counter)
    {
        private Result<(ExecutionTrace Trace, int Value)> Execute()
        {
            var value = Counter.Next();
            Trace.Record("read", value);
            return Ok((Trace, value));
        }
    }
}

internal sealed class VisitCounter
{
    public int Count { get; private set; }

    public int Next() => Count++;
}

[Step]
internal sealed partial record SelectOuterRangeVariable(ExecutionTrace Trace)
{
    private IStep<int> Execute()
        => from outer in Parts.RecordValue(Trace, "outer", 11)
           from inner in (
               from first in Parts.RecordValue(Trace, "first", 12)
               from last in Parts.RecordValue(Trace, "last", first + 2)
               select outer)
           select inner;
}
