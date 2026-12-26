namespace Foam.Benchmarks.Orders;

/// <summary>How the five asynchronous leaf calls complete.</summary>
public enum OrderWaitMode
{
    /// <summary>Every asynchronous leaf completes inline.</summary>
    Completed,

    /// <summary>Every asynchronous leaf yields once.</summary>
    Waiting
}
