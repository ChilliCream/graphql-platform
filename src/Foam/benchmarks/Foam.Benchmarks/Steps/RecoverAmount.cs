namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct RecoverAmount(MissingAmount Missing)
{
    private IStep<int> Execute()
        => Calculations
            .RequireAmount(Missing)
            .OrElse(failure =>
                failure switch
                {
                    MissingAmount error => Calculations.AddAmount(error.Amount, 0),
                    _ => failure
                }
            );
}
