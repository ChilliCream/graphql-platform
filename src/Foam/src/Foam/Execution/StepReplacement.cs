namespace Foam;

/// <summary>
/// Runs instead of a step in every composition of a <see cref="StepRuntime"/>, or only in the one that
/// <see cref="In"/> names. The generated <c>Replace</c> method of a step creates it.
/// </summary>
public abstract partial class StepReplacement
{
    private Type? _caller;
    private int? _call;

    private protected StepReplacement() { }

    internal abstract Type StepType { get; }

    /// <summary>
    /// Limits the replacement to the calls that one composition makes itself.
    /// </summary>
    /// <typeparam name="TComposition">The composition that calls the step.</typeparam>
    /// <param name="call">
    /// The call to replace, or null for every call. Calls of the step are numbered from 1 in written order, counting
    /// each written call once and placing each private method body at its first call.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="call"/> is less than 1.</exception>
    public StepReplacement In<TComposition>(int? call = null) where TComposition : IStep
    {
        if (call is { } number)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(number, 1, nameof(call));
        }

        var copy = (StepReplacement)MemberwiseClone();
        copy._caller = typeof(TComposition);
        copy._call = call;
        return copy;
    }

    // The caller is null when no composition makes the call. The call number is 0 when the caller does not know it.
    internal bool Matches(Type stepType, Type? caller, int call)
        => StepType == stepType && (_caller is null || _caller == caller) && (_call is null || _call == call);
}
