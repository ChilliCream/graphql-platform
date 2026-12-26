using System.Threading.Tasks.Sources;
using static Foam.Flow;

namespace Foam.Tests.ExecutionParity;

internal sealed class ParityProbe
{
    public List<string> Events { get; } = [];

    public AsyncLocal<int> Ambient { get; } = new();

    public ParityValue Value { get; } = new(4);

    public ParityMissingDetail Missing { get; } = new(4);

    public ParityDenied Denied { get; } = new(4);

    public InvalidOperationException Fault { get; } = new("Read failed.");

    public InvalidOperationException ConstructionFault { get; } = new("Secondary construction failed.");

    public bool SuspendRead { get; init; }

    public bool RejectCheck { get; init; }

    public bool FaultRead { get; init; }

    public bool CancelRead { get; init; }

    public bool CancelAfterRead { get; init; }

    public bool ThrowWhileBuildingSecondary { get; init; }

    public ParityMissing? RecoveryInput { get; set; }

    public int Build(string step, int id)
    {
        Record("build " + step, id);
        if (ThrowWhileBuildingSecondary && step == "secondary")
        {
            throw ConstructionFault;
        }

        return id;
    }

    public void Record(string step, int id) => Events.Add($"{step}({id}):{Ambient.Value}");
}

internal sealed class ParityServices(ParityProbe probe, CancellationTokenSource request) : IServiceProvider
{
    public ParityProbe Probe => probe;

    public ParityReadSource? PendingRead { get; private set; }

    public OperationCanceledException? ReadCancellation { get; private set; }

    public object? GetService(Type serviceType) => serviceType == typeof(ParityServices) ? this : null;

    public ValueTask<Result<ParityValue>> ReadAsync(int id, CancellationToken cancellationToken)
    {
        probe.Record("read", id);
        probe.Ambient.Value = 7;
        if (probe.CancelRead || probe.CancelAfterRead)
        {
            request.Cancel();
        }

        if (probe.CancelRead)
        {
            ReadCancellation = new OperationCanceledException("Read canceled.", cancellationToken);
        }

        Exception? fault = probe.FaultRead ? probe.Fault : ReadCancellation;
        if (probe.SuspendRead)
        {
            PendingRead = new(Ok(probe.Value), fault);
            return PendingRead.CreateValueTask();
        }

        if (fault is not null)
        {
            throw fault;
        }

        return new(Ok(probe.Value));
    }
}

internal sealed class ParityReadSource(Result<ParityValue> result, Exception? fault)
    : IValueTaskSource<Result<ParityValue>>
{
    private ManualResetValueTaskSourceCore<Result<ParityValue>> _source;

    public int Registrations { get; private set; }

    public int Consumptions { get; private set; }

    public ValueTask<Result<ParityValue>> CreateValueTask()
    {
        _source.Reset();
        return new(this, _source.Version);
    }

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

    public ValueTaskSourceStatus GetStatus(short token)
    {
        EnsureUnconsumed();
        return _source.GetStatus(token);
    }

    public void OnCompleted(
        Action<object?> continuation,
        object? state,
        short token,
        ValueTaskSourceOnCompletedFlags flags)
    {
        EnsureUnconsumed();
        Registrations++;
        _source.OnCompleted(continuation, state, token, flags);
    }

    public Result<ParityValue> GetResult(short token)
    {
        EnsureUnconsumed();
        Consumptions++;
        return _source.GetResult(token);
    }

    private void EnsureUnconsumed()
    {
        if (Consumptions != 0)
        {
            throw new InvalidOperationException("Read was already consumed.");
        }
    }
}
