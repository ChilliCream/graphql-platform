namespace HotChocolate.Fusion.Execution.Results;

/// <summary>
/// The outcome of mapping the value of a requirement from the composite result.
/// </summary>
internal enum RequirementMapResult
{
    /// <summary>
    /// The value was written.
    /// </summary>
    Mapped,

    /// <summary>
    /// The entity does not take part in the requirement, for instance because a path names no field of
    /// the result, or a <c>null</c> lands in a non-null position.
    /// </summary>
    NotApplicable,

    /// <summary>
    /// The entity does not take part in the requirement because a type condition does not match, or
    /// because the requirement reads a value that was not written for that reason. This is no failure.
    /// </summary>
    TypeNotApplicable,

    /// <summary>
    /// A value on the path of the requirement was never written to the result.
    /// </summary>
    Missing
}
