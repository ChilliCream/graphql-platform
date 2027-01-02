namespace Foam;

/// <summary>
/// A call of a step, as a <see cref="StepListener"/> sees it. It describes the call, not one execution:
/// the runtime passes the same instance every time the call runs.
/// </summary>
public sealed class StepInfo
{
    internal StepInfo(Type type, SourceLocation? location, bool isSynchronous)
    {
        Type = type;
        Name = DiagnosticTypeName.FormatName(type);
        Location = location;
        IsSynchronous = isSynchronous;
    }

    /// <summary>
    /// The type of the called step.
    /// </summary>
    public Type Type { get; }

    /// <summary>
    /// The name of the step type, including its containing types but excluding the namespace and type arguments.
    /// </summary>
    public string Name { get; }

    // The full name for telemetry. It is the same for every run of the call, so it is built only once.
    internal string TypeName => field ??= DiagnosticTypeName.Format(Type);

    /// <summary>
    /// Where a composition writes the call. Null when no composition writes it: for a step that the application
    /// runs, for a step input that the application passes in, and for a call of a chain that the application
    /// builds.
    /// </summary>
    public SourceLocation? Location { get; }

    /// <summary>
    /// Whether the step finishes without suspending.
    /// </summary>
    public bool IsSynchronous { get; }
}
