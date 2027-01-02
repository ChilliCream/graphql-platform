using static Foam.Analyzers.Generators.PlanLowering;

namespace Foam.Analyzers.Generators;

internal sealed partial class CompiledMethodPrinter
{
    // Writes what happens with a failure, or null when the method returns it.
    private Action<string>? _failure;

    public override string? VisitOrElse(OrElseNode node)
        => OrElse(
            _name,
            node.Type,
            node.Source,
            _admission,
            failure =>
            {
                Bind(node.Slot, failure);
                // The catch-all node also dispatches a terminal failure directly.
                var enter = node.Handler is FailNode ? Admission.Dispatch : Admission.Walk;
                return Visit(node.Handler, enter);
            });

    private void WriteFailure(string failure) => WriteFailure(_failure, failure);

    private void WriteFailure(Action<string>? write, string failure)
    {
        if (write is not null)
        {
            write(failure);
            return;
        }

        Line($"return {failure};");
    }

    private void Jump(FailureTarget target, string failure)
    {
        target.Used = true;
        Line($"{target.Name} = {failure};");
        Line($"goto {target.Label};");
    }

    private void PropagateFailure(string result)
    {
        Line($"if (!{result}.IsOk)");
        OpenBlock();
        WriteFailure(result + ".Error");
        CloseBlock();
    }

    private string? OrElse(
        string? name,
        string type,
        LoweredNode source,
        Admission admission,
        Func<string, string?> handler)
    {
        CheckCancellation(admission);
        var join = StartJoin(name);
        var target = new FailureTarget(Name("failure"), Name("recover"));
        var outer = _failure;
        _failure = failure => Jump(target, failure);
        var value = Visit(source, Admission.Walk);
        _failure = outer;
        if (value is null || !target.Used)
        {
            return value;
        }

        _statements.Insert(join.Start, new(Indent($"{FailureType} {target.Name};")));
        var done = Name("recovered");
        if (value.Length != 0)
        {
            Assign(join, value);
            Line($"goto {done};");
        }

        Line($"{target.Label}:");
        var handled = handler(target.Name);
        if (handled is null)
        {
            return null;
        }

        Assign(join, handled);
        if (value.Length != 0)
        {
            Line($"{done}:;");
        }
        return FinishJoin(join, type);
    }

    private sealed class FailureTarget(string name, string label)
    {
        public string Name { get; } = name;
        public string Label { get; } = label;
        public bool Used { get; set; }
    }
}
