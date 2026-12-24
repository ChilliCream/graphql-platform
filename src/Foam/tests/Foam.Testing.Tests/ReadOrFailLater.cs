namespace Foam.Testing.Tests;

[Step]
internal sealed partial record ReadOrFailLater(TaskCompletionSource Started, int Id)
{
    private async ValueTask<Result<int>> Execute()
    {
        Started.SetResult();
        await Task.Yield();
        return Id >= 0 ? Flow.Ok(Id) : Flow.Error(new Missing(Id));
    }
}
