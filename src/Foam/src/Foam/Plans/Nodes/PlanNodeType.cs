namespace Foam;

/// <summary>
/// Identifies the kind of a plan node.
/// </summary>
public enum PlanNodeType
{
    /// <summary>
    /// Identifies a call node.
    /// </summary>
    Call,

    /// <summary>
    /// Identifies a invoke node.
    /// </summary>
    Invoke,

    /// <summary>
    /// Identifies a then node.
    /// </summary>
    Then,

    /// <summary>
    /// Identifies a do node.
    /// </summary>
    Do,

    /// <summary>
    /// Identifies a map node.
    /// </summary>
    Map,

    /// <summary>
    /// Identifies an or-else node.
    /// </summary>
    OrElse,

    /// <summary>
    /// Identifies a ok node.
    /// </summary>
    Ok,

    /// <summary>
    /// Identifies a fail node.
    /// </summary>
    Fail,

    /// <summary>
    /// Identifies a finally node.
    /// </summary>
    Finally,

    /// <summary>
    /// Identifies a using node.
    /// </summary>
    Using,

    /// <summary>
    /// Identifies a provide node.
    /// </summary>
    Provide,

    /// <summary>
    /// Identifies a lambda node.
    /// </summary>
    Lambda,

    /// <summary>
    /// The parameter introduced by this node.
    /// </summary>
    Parameter,

    /// <summary>
    /// Identifies a conditional node.
    /// </summary>
    Conditional,

    /// <summary>
    /// Identifies a switch node.
    /// </summary>
    Switch,

    /// <summary>
    /// Identifies a for-each node.
    /// </summary>
    ForEach,

    /// <summary>
    /// Identifies a WhenAll node.
    /// </summary>
    WhenAll,

    /// <summary>
    /// Identifies a Validate node.
    /// </summary>
    Validate,

    /// <summary>
    /// Identifies a parallel for-each node.
    /// </summary>
    ParallelForEach
}
