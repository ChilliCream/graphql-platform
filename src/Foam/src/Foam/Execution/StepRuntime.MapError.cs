using System.ComponentModel;
using System.Diagnostics;

namespace Foam;

public sealed partial class StepRuntime
{
    /// <summary>
    /// Translates a MapError result to a failure, preserving the original tag on pass-through.
    /// </summary>
    /// <param name="value">The value returned by the selector.</param>
    /// <param name="original">The original failure.</param>
    /// <returns>The failure to propagate.</returns>
    /// <exception cref="InvalidOperationException">The selector returned null or a step.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [StackTraceHidden]
    public static Failure TranslateMappedError(object? value, Failure original)
    {
        if (ReferenceEquals(value, original.Value))
        {
            return original;
        }

        return value switch
        {
            Failure replacement => PreserveFailure(replacement, original),
            null => throw ThrowHelper.InvalidMapErrorResult(null),
            IStep => throw ThrowHelper.InvalidMapErrorResult(value.GetType()),
            _ => new Failure(value, value.GetType())
        };
    }

    [StackTraceHidden]
    internal static Failure PreserveFailure(Failure returned, Failure original)
        => ReferenceEquals(returned.Value, original.Value) ? original : returned;
}
