using static Foam.Flow;
namespace Foam.Tests.Transactions;

internal sealed record Lease(int Id);

internal sealed record CommitFailed;

internal sealed record WriteFailed;

internal sealed class Database : IServiceProvider
{
    public int Count { get; set; }

    public bool FailWrite { get; set; }

    public bool FailCommit { get; set; }

    public List<(string Operation, Lease Lease, CancellationToken Token)> Operations { get; } = [];

    public IEnumerable<string> Calls => Operations.Select(operation => operation.Operation);

    public object? GetService(Type type) => type == typeof(Database) ? this : null;
}

internal static partial class Writes
{
    [Step]
    internal readonly partial record struct Begin(int Level)
    {
        private Result<Lease> Execute(Database db, CancellationToken cancellationToken)
        {
            var lease = new Lease(++db.Count);
            db.Operations.Add(($"begin:{Level}", lease, cancellationToken));
            return Ok(lease);
        }
    }

    [Step]
    internal readonly partial record struct Commit(Lease Lease)
    {
        private Result<Unit> Execute(Database db, CancellationToken cancellationToken)
        {
            db.Operations.Add(($"commit:{Lease.Id}", Lease, cancellationToken));
            return db.FailCommit ? Error(new CommitFailed()) : Ok();
        }
    }

    [Step]
    internal readonly partial record struct Release(Lease Lease)
    {
        private Result<Unit> Execute(Database db, CancellationToken cancellationToken)
        {
            db.Operations.Add(($"release:{Lease.Id}", Lease, cancellationToken));
            return Ok();
        }
    }

    [Step]
    internal readonly partial record struct Insert
    {
        private Result<int> Execute(Database db, [Scoped] Lease lease, CancellationToken cancellationToken)
        {
            db.Operations.Add(($"insert:{lease.Id}", lease, cancellationToken));
            return db.FailWrite ? Error(new WriteFailed()) : Ok(lease.Id);
        }
    }

    [Step]
    internal sealed partial record Transaction<T>(IStep<T> Next, int Level = 3)
    {
        private IStep<T> Execute()
            => Using(Writes.Begin(Level), tx => Provide(Next, tx).Do(Writes.Commit(tx)), tx => Writes.Release(tx));
    }
}

[Step]
internal sealed partial record AddItem
{
    private IStep<int> Execute() => Writes.Transaction(Writes.Insert());
}
