namespace Foam.ForwardingFixtures;

// The task is faulted. An async method that throws the same exception would return a canceled one.
[Step]
public sealed partial record GeneratedFaultedLeaf(OperationCanceledException Error)
{
    private ValueTask<Result<int>> Execute() => ValueTask.FromException<Result<int>>(Error);
}
