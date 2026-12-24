using static Foam.Flow;

namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct RequireAmount(MissingAmount Missing)
{
    private Result<int> Execute() => Error(Missing);
}
