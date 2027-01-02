namespace Foam.Analyzers.Helpers;

/// <summary>
/// What a site that names composition operations asks about an operation.
/// </summary>
[Flags]
internal enum CompositionOperationFlags
{
    None = 0,

    /// <summary>An extension method of a step that chains one step after another: <c>Then</c>, <c>Map</c>, ...</summary>
    Fluent = 1,

    /// <summary>A function of <c>Foam.Flow</c> that a composition calls by its bare name.</summary>
    FlowFunction = 2,

    /// <summary>Runs a callback on the value of the step before it: <c>Then</c> and <c>Do</c>.</summary>
    Continuation = 4,

    /// <summary>Takes a handler for the failure of the step before it: <c>OrElse</c> and <c>MapError</c>.</summary>
    ErrorHandler = 8,

    /// <summary>Produces the outcome of a step from a value: <c>Ok</c> and <c>Error</c>.</summary>
    LeafOutcome = 16,

    /// <summary>Takes a callback that returns a value that is copied into the plan: <c>Then</c>, <c>Do</c>, <c>Map</c>.</summary>
    Projection = 32,

    /// <summary>
    /// Counts as a combinator for the composition style: the fluent operations and the query operators.
    /// </summary>
    Combinator = 64,

    /// <summary>Takes a step that is composed in place of a value as an argument.</summary>
    ComposedArgument = 128
}
