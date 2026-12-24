using Foam;
using static Foam.Flow;

namespace Transactions;

[Step]
internal readonly partial record struct Commit(Lease Lease)
{
    private Result<Unit> Execute() => Lease.Commit() ? Ok() : Error(new CommitFailed());
}
