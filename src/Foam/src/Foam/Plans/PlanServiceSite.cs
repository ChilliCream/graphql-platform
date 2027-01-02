using System.Collections.Immutable;

namespace Foam;

/// <summary>
/// A call site that requires a missing service or does not fully describe its service requirements.
/// </summary>
public sealed class PlanServiceSite
{
    internal PlanServiceSite(Type stepType, SourceLocation? location)
    {
        StepType = stepType;
        Location = location;
    }

    /// <summary>
    /// The step type recorded on the call node.
    /// </summary>
    public Type StepType { get; }

    /// <summary>
    /// The call's authored source location, if known.
    /// </summary>
    public SourceLocation? Location { get; }

    internal ImmutableArray<Type> PrivatePath { get; init; }
}
