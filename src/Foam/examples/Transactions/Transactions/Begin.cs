using Foam;
using static Foam.Flow;

namespace Transactions;

[Step]
internal readonly partial record struct Begin
{
    private Result<Lease> Execute(ProjectStore store)
    {
        store.Trace.Add("begin");
        if (store.BusyAttempts > 0)
        {
            store.BusyAttempts--;
            return Error(new StoreBusy());
        }
        return Ok(new Lease(store));
    }
}
