using static Foam.Flow;
using M = global::Mocha.Mediator;

namespace Foam.Mocha.Tests;

[Step]
internal sealed partial record PendingQuery(int Id) : M.IQuery<int>
{
    private IStep<int> Execute() => Steps.WaitForQueryRelease(Id);
}

[Step]
internal sealed partial record WaitForQueryRelease(int Id)
{
    private async ValueTask<Result<int>> Execute(QueryGate gate, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        return Ok(Id);
    }
}

internal sealed class QueryGate
{
    private readonly TaskCompletionSource _bothEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _entered;

    public Task BothEntered => _bothEntered.Task;

    public Task WaitAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Increment(ref _entered) == 2)
        {
            _bothEntered.SetResult();
        }

        return _release.Task.WaitAsync(cancellationToken);
    }

    public void Release() => _release.SetResult();
}
