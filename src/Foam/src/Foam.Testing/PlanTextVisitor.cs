using System.Text;

namespace Foam.Testing;

internal sealed class PlanTextVisitor : PlanVisitor
{
    private readonly StringBuilder _text = new();
    private readonly HashSet<PlanNode> _active = [with(ReferenceEqualityComparer.Instance)];
    private int _depth;

    internal string ToText(PlanNode root)
    {
        Visit(root);
        return _text.ToString();
    }

    public override PlanNode Visit(PlanNode node)
    {
        if (!_active.Add(node))
        {
            Append("(recursive link)");
            return node;
        }

        try
        {
            if (node.NodeType is not (PlanNodeType.Call or PlanNodeType.Parameter))
            {
                Append($"{node.NodeType}{CompiledMarker(node)}");
            }

            _depth++;
            return base.Visit(node);
        }
        finally
        {
            _depth--;
            _active.Remove(node);
        }
    }

    protected override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
    {
        var reads = node.ParametersRead.IsEmpty
            ? string.Empty
            : $" (reads: {string.Join(", ", node.ParametersRead.Select(static parameter => parameter.Name))})";
        Append($"Call {typeof(TStep)}{reads}{CompiledMarker(node)}", _depth - 1);
        if (node.Plan is { } plan)
        {
            Visit(plan);
        }

        return node;
    }

    protected override PlanNode VisitParameter(ParameterNode node)
    {
        Append($"Parameter {node.Name}: {node.Type}", _depth - 1);
        return node;
    }

    private static string CompiledMarker(PlanNode node) => node.HasCompiledMethod ? " (compiled)" : string.Empty;

    private void Append(string line) => Append(line, _depth);

    private void Append(string line, int depth) => _text.Append(' ', 2 * depth).Append(line).Append('\n');
}
