namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct RejectAmount(MissingAmount Missing)
{
    private IStep<int> Execute()
        => Calculations.RequireAmount(Missing).Then(static _ => Calculations.UnexpectedContinuation());
}
