using static Foam.Benchmarks.Steps;

namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct RejectAmount(MissingAmount Missing)
{
    private IStep<int> Execute() => RequireAmount(Missing).Then(static _ => UnexpectedContinuation());
}
