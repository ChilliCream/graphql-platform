using Foam;
using Foam.Resilience;
using static Foam.Flow;
using static Foam.Resilience.Schedule;
using static Transactions.Steps;

namespace Transactions;

[Step]
internal sealed partial record Transaction<T>(IStep<T> Next)
{
    private IStep<T> Execute()
        => Using(
            Begin().Retry(On<StoreBusy>(Recurs(2) & Spaced(TimeSpan.FromMilliseconds(10)))),
            lease => Provide(Next, lease).Do(Commit(lease)));
}
