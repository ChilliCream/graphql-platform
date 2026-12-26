namespace Foam;

/// <summary>
/// Marks the declared errors of a step for the analyzer. It has no members: read a failure from the
/// typed result of the step instead.
/// </summary>
public interface IStep<T, TError> : IStep<T>;
