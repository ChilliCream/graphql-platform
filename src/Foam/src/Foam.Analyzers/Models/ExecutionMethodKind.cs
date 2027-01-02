namespace Foam.Analyzers.Models;

internal enum ExecutionMethodKind
{
    Sync,
    ValueTask,
    Task,
    Composition
}
