using static Foam.Testing.Tests.Steps;

namespace Foam.Testing.Tests;

[Step]
internal sealed partial record ReadAsyncPair(TaskCompletionSource FirstStarted, TaskCompletionSource SecondStarted, Task<int> Input)
{
    private IStep<int> Execute()
        => ReadLater(FirstStarted, Input).Then(number => ReadOrFailLater(SecondStarted, number + 1));
}
