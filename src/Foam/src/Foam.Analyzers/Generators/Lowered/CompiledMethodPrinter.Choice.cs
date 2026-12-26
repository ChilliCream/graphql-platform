namespace Foam.Analyzers.Generators;

internal sealed partial class CompiledMethodPrinter
{
    private int _indent;

    public override string? VisitConditional(ConditionalNode node)
    {
        var name = _name;
        CheckCancellation(_admission);
        var condition = Visit(node.Test, Admission.Walk, "condition");
        return condition is null or ""
            ? condition
            : Choose(name, node.Type, [(Use(condition), node.WhenTrue)], () => Visit(node.WhenFalse, Admission.Walk));
    }

    public override string? VisitSwitch(SwitchNode node)
    {
        var name = _name;
        CheckCancellation(_admission);
        var selected = Visit(node.Test, Admission.Walk, "arm");
        // The authored pattern helper has already selected an integer arm index.
        return selected is null or ""
            ? selected
            : Choose(
                name,
                node.Type,
                node.Arms.Select((body, index) => (FormattableString.Invariant($"{Use(selected)} == {index}"), body)),
                UnreachableBranch);
    }

    private string? Choose(
        string? name,
        string type,
        IEnumerable<(string Test, LoweredNode Body)> branches,
        Func<string?> otherwise)
    {
        var join = StartJoin(name);
        var keyword = "if";
        foreach (var (test, body) in branches)
        {
            Line($"{keyword} ({test})");
            if (!WriteBranch(join, () => Visit(body, Admission.Walk)))
            {
                return null;
            }
            keyword = "else if";
        }

        Line("else");
        return WriteBranch(join, otherwise) ? FinishJoin(join, type) : null;
    }

    private string UnreachableBranch()
    {
        CheckCancellation(Admission.Walk);
        Line("throw new global::System.Diagnostics.UnreachableException();");
        return "";
    }

    private bool WriteBranch(SuccessJoin join, Func<string?> body)
    {
        OpenBlock();
        var value = body();
        if (value is null)
        {
            return false;
        }
        Assign(join, value);
        CloseBlock();
        return true;
    }

    private void OpenBlock()
    {
        Line("{");
        _indent += 4;
    }

    private void CloseBlock()
    {
        _indent -= 4;
        Line("}");
    }

    private string Indent(string statement)
        => _indent == 0 || statement.StartsWith("#", StringComparison.Ordinal)
            ? statement
            : new string(' ', _indent) + statement;

    private SuccessJoin StartJoin(string? name) => new(Name(name ?? "value"), _statements.Count);

    private void Assign(SuccessJoin join, string value)
    {
        if (value.Length != 0)
        {
            join.Assigned = true;
            Line($"{join.Name} = {Use(value)};");
        }
    }

    private string FinishJoin(SuccessJoin join, string type)
    {
        if (!join.Assigned)
        {
            return "";
        }
        _statements.Insert(join.Start, new(Indent($"{type} {join.Name};")));
        // A join that no later operation reads would trigger CS0219.
        _statements.Add(new(Indent($"_ = {join.Name};"), join.Name, IsRead: false));
        return join.Name;
    }

    private sealed class SuccessJoin(string name, int start)
    {
        public string Name { get; } = name;
        public int Start { get; } = start;
        public bool Assigned { get; set; }
    }
}
