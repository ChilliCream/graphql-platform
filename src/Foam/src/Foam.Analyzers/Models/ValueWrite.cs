using Foam.Analyzers.Analysis;

namespace Foam.Analyzers.Models;

/// <summary>
/// A use of a value that changes it, or that can change it depending on the type of the value. A value from a
/// generated factory has no type until the plan is linked.
/// </summary>
/// <param name="Value">The value that the use can change.</param>
/// <param name="Member">The path of the used member, or null when the value itself is assigned.</param>
internal readonly record struct ValueWrite(ValueReference Value, string? Member = null)
{
    /// <summary>
    /// Whether the use changes every value that is not a reference, such as an assignment to a field.
    /// </summary>
    public bool WritesAnyValueType { get; init; }

    public bool AppliesTo(FlowTypeInfo? type)
        => Member is null
        || type is { IsReferenceType: false }
            && (WritesAnyValueType || WritingMembers.Contains(type.WritingMembers, Member));
}
