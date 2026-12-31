namespace Foam.Testing.Tests;

[Step]
internal sealed partial record ReadAsyncPair(TaskCompletionSource FirstStarted, TaskCompletionSource SecondStarted, Task<int> Input)
{
    private IStep<int> Execute()
        => new ReadLater(FirstStarted, Input).Then(number => new ReadOrFailLater(SecondStarted, number + 1));
}
