namespace Foam.Testing.Tests;

[Step]
internal sealed partial record ReadLater(TaskCompletionSource Started, Task<int> Input)
{
    private async ValueTask<Result<int>> Execute()
    {
        Started.SetResult();
        return Flow.Ok(await Input.ConfigureAwait(false));
    }
}
