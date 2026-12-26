namespace Foam;

/// <summary>
/// Pairs a test value with a branch.
/// </summary>
public sealed class SwitchCase<TRoot, TTest, TResult>
{
    internal SwitchCase(TTest test, PlanNode<TRoot, TResult> body)
    {
        ArgumentNullException.ThrowIfNull(body);

        Test = test;
        Body = body;
    }

    /// <summary>
    /// The test that selects this branch or handler.
    /// </summary>
    public TTest Test { get; }

    /// <summary>
    /// The plan fragment executed by this node.
    /// </summary>
    public PlanNode<TRoot, TResult> Body { get; }

    /// <summary>
    /// Returns this instance if the supplied values are unchanged; otherwise returns a copy.
    /// </summary>
    public SwitchCase<TRoot, TTest, TResult> Update(PlanNode<TRoot, TResult> body)
        => ReferenceEquals(body, Body) ? this : new(Test, body);
}
