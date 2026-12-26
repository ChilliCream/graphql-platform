namespace Foam.ForwardingFixtures;

// The test completes the task, also after the leaf returned it.
[Step]
public sealed partial record LateFaultLeaf(TaskCompletionSource<Result<int>> Source)
{
    private ValueTask<Result<int>> Execute() => new(Source.Task);
}
