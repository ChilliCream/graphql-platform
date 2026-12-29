using System.Runtime.CompilerServices;

namespace Foam;

/// <summary>
/// Creates completed steps and controls when and how steps run.
/// </summary>
public static partial class Flow
{
    /// <summary>
    /// Returns a successful value.
    /// </summary>
    public static Result<T> Ok<T>(T value) => new(value);

    /// <summary>
    /// Runs the step and takes its result, so that the branches of a conditional or switch expression
    /// have a common type. Only a composition can use it.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The call is not part of a composition, so nothing runs the step.
    /// </exception>
    [OverloadResolutionPriority(1)]
    public static Result<T> Ok<T, TKind>(IRunnable<T, TKind> step)
    {
        _ = step;
        throw ThrowHelper.OkOutsideComposition();
    }

    /// <summary>
    /// Completes a check or an action.
    /// </summary>
    public static Result<Unit> Ok() => new(default);

    /// <summary>
    /// Declares a failure. OrElse and MapError receive the error and match it like a C# switch.
    /// </summary>
    public static Failure Error<TError>(TError error) where TError : notnull
    {
        ArgumentNullException.ThrowIfNull(error);

        return new(error, typeof(TError));
    }

    /// <summary>
    /// Provides a resource while the child runs. Ownership remains with the caller.
    /// A supplied CancellationToken becomes the child's execution token. During cleanup, the execution
    /// token and provided tokens resolved from scope are non-cancellable, including within nested providers.
    /// </summary>
    public static IStep<T> Provide<T, TResource>(IStep<T> child, TResource resource) where TResource : notnull
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(resource);

        return new ProvideStep<T, TResource>(child, resource);
    }

    /// <summary>
    /// Runs a child with the supplied token and maps acknowledged cancellation to a declared failure
    /// unless the caller also requested cancellation. Throughout cleanup, execution and scoped tokens
    /// are non-cancellable and the cancellation mapper is inactive, including within nested providers.
    /// </summary>
    public static IStep<T> Provide<T>(IStep<T> child, CancellationToken resource, Func<Failure> onCancellation)
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(onCancellation);

        return new ProvideCancellationStep<T>(child, resource, onCancellation);
    }

    /// <summary>
    /// Gives the branches of a conditional or switch expression the common type that C# needs.
    /// Returns the selected step itself.
    /// </summary>
    public static IStep<T> Choice<T>(IStep<T> choice)
    {
        ArgumentNullException.ThrowIfNull(choice);

        return choice;
    }

    /// <summary>
    /// Runs the action when the condition is true. A skipped action succeeds.
    /// </summary>
    public static IStep<Unit> When(bool condition, IStep<Unit> action)
    {
        ArgumentNullException.ThrowIfNull(action);

        return condition ? action : Ok();
    }
}
