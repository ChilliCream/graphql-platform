using Foam;
using Foam.Resilience;
using static Foam.Flow;
using static Foam.Resilience.Schedule;

namespace Transactions;

public static partial class Operators
{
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

    [Step]
    internal readonly partial record struct Commit(Lease Lease)
    {
        private Result<Unit> Execute() => Lease.Commit() ? Ok() : Error(new CommitFailed());
    }

    [Step]
    internal sealed partial record Transaction<T>(IStep<T> Next)
    {
        private IStep<T> Execute()
            => Using(
                Operators.Begin().Retry(On<StoreBusy>(Recurs(2) & Spaced(TimeSpan.FromMilliseconds(10)))),
                lease => Provide(Next, lease).Do(Operators.Commit(lease)));
    }
}
