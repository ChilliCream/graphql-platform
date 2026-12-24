namespace Foam;

/// <summary>
/// Identifies a value introduced by a lambda. Reads are compiled into call factories, not executed as nodes.
/// </summary>
public abstract class ParameterNode : PlanNode
{
    internal ParameterNode(string name, SourceLocation? location) : base(location)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        Name = name;
    }

    /// <summary>
    /// The kind of this node.
    /// </summary>
    public override PlanNodeType NodeType => PlanNodeType.Parameter;

    /// <summary>
    /// The authored name of the parameter.
    /// </summary>
    public string Name { get; }

    internal override PlanNode Accept(PlanVisitor visitor) => visitor.VisitParameter(this);
}
