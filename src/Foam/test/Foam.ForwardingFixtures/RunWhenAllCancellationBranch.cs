namespace Foam.ForwardingFixtures;

// Returns the ValueTask of the test unchanged, so that the test controls when the continuation runs.
public static partial class CancellationBranches
{
    [Step]
    public sealed partial record RunWhenAllCancellationBranch(Func<StepContext, ValueTask<Result<int>>> Body)
    {
        private ValueTask<Result<int>> Execute(StepContext context) => Body(context);
    }
}
