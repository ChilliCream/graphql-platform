namespace Foam.Analyzers.Generators;

internal sealed partial class CompiledMethodPrinter
{
    public override string? VisitForEach(ForEachNode node)
    {
        var name = _name;
        CheckCancellation(_admission);
        if (Visit(node.Source, Admission.Walk, "source") is not { Length: > 0 } input)
        {
            return null;
        }

        Line($"global::System.ArgumentNullException.ThrowIfNull({Use(input)}, \"source\");");
        var results = Local(
            "results",
            $"global::System.Collections.Immutable.ImmutableArray.CreateBuilder<{node.BodyType}>()");
        var local = Name(AuthorName(node.Item) ?? "item");
        Line($"foreach (var {local} in {Use(input)})");
        OpenBlock();
        Bind(node.Item, local);
        var value = Visit(node.Body, Admission.Walk);
        if (value is null)
        {
            return null;
        }

        if (value.Length != 0)
        {
            Line($"{results}.Add({Use(value)});");
        }

        CloseBlock();
        return Local(name ?? "value", $"{results}.ToImmutable()");
    }

    // The body is the only part of the site: the parent evaluates the operands, and the runtime runs the loop.
    public override string? VisitParallelForEach(ParallelForEachNode node)
        => EmitSite(
            node,
            new("ParallelForEach", $"{node.Item.Type}, {node.BodyType}", node.Location) { Loop = node },
            [new("Body", node.Body, node.BodyType) { Resource = node.Item }]);

    // The walk checks for cancellation before the source and again before the limit, also an omitted one.
    private string? ReadOperands(ParallelForEachNode loop)
    {
        if (Visit(loop.Source, Admission.Walk, "source") is not { Length: > 0 } source)
        {
            return null;
        }

        CheckCancellation(Admission.Walk);
        var limit = "-1";
        if (loop.Limit is not null)
        {
            if (Visit(loop.Limit, Admission.Walk, "limit") is not { Length: > 0 } value)
            {
                return null;
            }
            limit = Use(value);
        }
        return $"{Use(source)}, {limit}, {(loop.CollectResults ? "true" : "false")}, ";
    }
}
