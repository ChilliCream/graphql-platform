using System.ComponentModel;
using System.Diagnostics;

namespace Foam;

public abstract partial class StepReplacement
{
    /// <summary>
    /// Replaces a step by a function that receives the step and the context of the call. For generated code. Call the
    /// generated Replace method of the step, which only accepts the errors that the step declares.
    /// </summary>
    /// <remarks>
    /// This type does not check the errors. When the function returns an error that the step does not declare, a
    /// compiled composition can throw where a walk of its plan returns the error: the generated code of a call that
    /// cannot fail reads the value without a check.
    /// </remarks>
    /// <typeparam name="TStep">The step to replace.</typeparam>
    /// <typeparam name="T">The value of the step.</typeparam>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [StackTraceHidden]
    public sealed class For<TStep, T> : StepReplacement, IStepReplacement<T> where TStep : IStep<T>
    {
        private readonly Func<TStep, StepContext, ValueTask<Result<T>>> _run;

        /// <summary>
        /// Creates a replacement for every call of the step.
        /// </summary>
        /// <param name="run">The function that runs instead of the step.</param>
        /// <exception cref="ArgumentNullException"><paramref name="run"/> is null.</exception>
        public For(Func<TStep, StepContext, ValueTask<Result<T>>> run)
        {
            ArgumentNullException.ThrowIfNull(run);

            _run = run;
        }

        internal override Type StepType => typeof(TStep);

        async ValueTask<Result<T>> IStepReplacement<T>.RunAsync(IStep<T> step, StepContext context)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var result = await _run((TStep)step, context).ConfigureAwait(false);
            return result.IsInitialized ? result : throw ThrowHelper.NoReplacementOutcome();
        }
    }
}
