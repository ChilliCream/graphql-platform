namespace Foam;

// A root shared by the frames of an asynchronous walk; a ref cannot cross an await.
internal sealed class RootHolder<TRoot>(TRoot value)
{
    private ExecutionContext? _ambient;

    public TRoot Value = value;

    // A compiled composition is a single method, so a step in it reads the AsyncLocal values that the steps before it
    // wrote. A walk runs an async method for each operator, and .NET restores the ambient context when one returns.
    // The walk therefore notes the context after each part that has ended, and an operator that has ended puts it back.
    // That includes a part that threw: the cleanup of a Using or Finally runs after it.
    public void NoteAmbient() => _ambient = ExecutionContext.Capture();

    public ValueTask<TResult> KeepAmbient<TResult>(ValueTask<TResult> pending)
    {
        PutBackAmbient(pending.IsCompleted);
        return pending;
    }

    public ValueTask KeepAmbient(ValueTask pending)
    {
        PutBackAmbient(pending.IsCompleted);
        return pending;
    }

    private void PutBackAmbient(bool hasEnded)
    {
        // Null while the application suppresses the flow: there is then no context to put back.
        if (hasEnded && _ambient is { } ambient)
        {
            ExecutionContext.Restore(ambient);
        }
    }
}
