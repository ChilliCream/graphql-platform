namespace Foam;

// Runs a replacement for a call that knows the value of the step but not its type.
internal interface IStepReplacement<T>
{
    ValueTask<Result<T>> RunAsync(IStep<T> step, StepContext context);
}
