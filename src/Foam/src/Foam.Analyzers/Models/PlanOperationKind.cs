namespace Foam.Analyzers.Models;

internal enum PlanOperationKind
{
    Unknown,
    Call,
    Wrapper,
    Variable,
    Bind,
    Do,
    Fallback,
    Choice,
    Ok,
    Fail,
    Sequence,
    From,
    Let,
    Where,
    Select,
    Finally,
    Provide,
    Using,
    When,
    HandwrittenCall,
    FailureRead,
    ForEach,
    WhenAll,
    ParallelForEach,
    Validate,
    IfNull,
    ResultCall
}
