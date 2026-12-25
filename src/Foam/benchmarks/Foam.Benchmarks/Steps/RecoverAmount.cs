using static Foam.Benchmarks.Steps;

namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct RecoverAmount(MissingAmount Missing)
{
    private IStep<int> Execute()
        => RequireAmount(Missing).OrElse(failure => failure switch { MissingAmount error => AddAmount(error.Amount, 0), _ => failure });
}
