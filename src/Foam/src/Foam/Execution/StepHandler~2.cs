namespace Foam;

// Runs in place of a call: a listener around it, a replacement, or both.
internal delegate ValueTask<Result<T>> StepHandler<T, TStep>(in StepCall<T, TStep> call) where TStep : IStep<T>;
