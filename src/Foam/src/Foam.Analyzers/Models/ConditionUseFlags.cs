namespace Foam.Analyzers.Models;

/// <summary>
/// Where an identifier of a condition stands, which decides how a null fact can rename it.
/// </summary>
[Flags]
internal enum ConditionUseFlags
{
    None = 0,

    // A type, or a constant that a pattern names. The condition reads no variable here.
    TypeName = 1,

    // The expression a member is accessed on.
    Receiver = 2,
    Interpolated = 4,

    // An anonymous object member or a tuple element that takes its name from the identifier.
    AnonymousMember = 8,
    TupleElement = 16
}
