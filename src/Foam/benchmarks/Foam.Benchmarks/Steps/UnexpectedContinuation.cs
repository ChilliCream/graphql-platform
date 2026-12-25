namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct UnexpectedContinuation
{
    private Result<int> Execute() => throw new InvalidOperationException("A failed chain must skip its continuation.");
}
