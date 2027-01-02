using System.Collections.Immutable;
using static Foam.Flow;

namespace Foam.Hosting.Tests;

internal sealed class AuditLog;

internal sealed class Archive;

internal sealed class Ledger;

internal sealed class Vault;

[Step]
internal sealed partial record WriteAudit
{
    private int Execute(AuditLog log) => 1;
}

[Step]
internal sealed partial record ReadStore<T>
{
    private int Execute(IStore<T> store) => 1;
}

[Step]
internal sealed partial record CountArchive
{
    private IStep<int> Execute() => new ReadStore<Archive>().Map(static count => count);
}

[Step]
internal sealed partial record CountLedgers(ImmutableArray<int> Ids)
{
    private IStep<ImmutableArray<int>> Execute()
        => ParallelForEach(Ids, static _ => new ReadStore<Ledger>(), maxDegreeOfParallelism: 2);
}

[Step]
internal sealed partial record CountVaults
{
    private IStep<(int, int)> Execute() => Validate(new ReadStore<Vault>(), new CheckSeal());
}

internal sealed record SealBroken;

[Step]
internal sealed partial record CheckSeal
{
    private Result<int> Execute() => Error(new SealBroken());
}

[Step]
internal sealed partial record CountArchiveStock
{
    private IStep<int> Execute() => new HostingFixtures.Domain.CountStock<Archive>();
}

[Step]
internal sealed partial record ReadPrice
{
    private IStep<int> Execute() => new HostingFixtures.Domain.GetPrice();
}
