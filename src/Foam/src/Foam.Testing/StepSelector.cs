namespace Foam.Testing;

/// <summary>
/// Selects calls by the exact type of their step.
/// </summary>
public sealed class StepSelector
{
    private readonly Func<CallSite, bool> _matches;

    private StepSelector(Type stepType)
    {
        RuntimeType = stepType;
        _matches = call => call.StepType == stepType;
    }

    internal StepSelector(Func<CallSite, bool> select)
    {
        ArgumentNullException.ThrowIfNull(select);

        _matches = select;
    }

    internal Type? RuntimeType { get; }

    internal bool Matches(CallSite call) => _matches(call);

    /// <summary>
    /// Matches the call's exact static step type, or checks the constructed step's exact runtime type
    /// when the selected type is concrete and the broader static type can hold it.
    /// </summary>
    public static StepSelector OfType<TStep>() => new(typeof(TStep));
}
