namespace Foam.Analyzers.Models;

/// <summary>
/// Describes what an authored execution method returns after awaiting, if necessary.
/// </summary>
internal enum ExecutionReturn
{
    Result,
    Value,
    Nothing,
    Composition
}
