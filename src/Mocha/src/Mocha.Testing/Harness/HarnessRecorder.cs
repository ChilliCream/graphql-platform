namespace Mocha.Testing;

/// <summary>
/// The shared state of the harness of one host.
/// </summary>
// The runtime resolves its listeners while it is built, so neither the listener nor the recorder
// can depend on it.
internal sealed class HarnessRecorder(TimeProvider? clock = null)
{
    private readonly object _sync = new();
    private readonly WorkLedger _ledger = new(clock ?? TimeProvider.System);

    public void Record(HarnessEvent item)
    {
        lock (_sync)
        {
            _ledger.Account(item);
        }
    }

    public IReadOnlyList<PendingWork> Pending()
    {
        lock (_sync)
        {
            return WorkLedger.Pending([_ledger]);
        }
    }
}
