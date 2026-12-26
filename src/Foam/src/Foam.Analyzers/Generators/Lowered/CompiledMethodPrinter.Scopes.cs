using Foam.Analyzers.Models;
using static Foam.Analyzers.Generators.PlanLowering;

namespace Foam.Analyzers.Generators;

internal sealed partial class CompiledMethodPrinter
{
    private const string ExceptionType = "global::System.Exception";

    private readonly SynchronousNodeVisitor _synchronous;

    // The context that the statements use: Provide and a cleanup replace it.
    private string _context = "context";

    // Whether the statements belong to a part of an operator. The check in front of a call has a source line only there.
    private bool _isPart;

    public override string? VisitFinally(FinallyNode node)
        => EmitScope(
            new(node, "Finally", $"{_owner}, {node.Type}", node.Type, node.Location),
            (printer, site, name) =>
                printer.WriteCleanup(
                    new(node, "Cleanup", node.Type, name),
                    () => printer.EmitPart(site, new("Body", node.Body, node.Type) { Location = node.Location }),
                    () => printer.EmitPart(site, new("Cleanup", node.Cleanup, Unit) { Location = node.Location })));

    public override string? VisitUsing(UsingNode node)
        => EmitScope(
            new(node, "Using", $"{_owner}, {node.Resource.Type}, {node.Type}", node.Type, node.Location),
            (printer, site, name) => printer.WriteUsing(node, site, name));

    public override string? VisitProvide(ProvideNode node)
        => node.HasCompiledForm
            ? EmitScope(
                new(node, "Provide", $"{_owner}, {node.ResourceType}, {node.Type}", node.Type, node.Location),
                (printer, site, name) => printer.WriteProvide(node, site, name))
            : null;

    // An async method keeps the AsyncLocal writes of its steps to itself. The parts of a scope and the step after it
    // read the writes of synchronous steps, so a scope of only such steps is written into the method that contains it.
    // Any other scope is a method of its own.
    private string? EmitScope(ScopeShape shape, Func<CompiledMethodPrinter, SiteState, string?, string?> write)
    {
        var (admission, name) = (_admission, _name);
        var state = new SiteState("__FoamSite_" + shape.Node.Name, _owner, new());
        SiteFields.Add(
            new("Site_" + shape.Node.Name, $"{FoamType}{shape.Kind}Node<{shape.NodeTypes}>", shape.Node.Name));
        CheckCancellation(admission, shape.Location);
        if (_synchronous.IsSynchronous(shape.Node))
        {
            var isPart = _isPart;
            _isPart = true;
            var written = write(this, state, name);
            _isPart = isPart;
            return written;
        }

        var printer = new CompiledMethodPrinter(this, state.Captures);
        var statements = printer.Build(write(printer, state, null), shape.Type);
        if (statements.IsDefault)
        {
            return null;
        }

        var run = new SitePart("Run", shape.Node, shape.Type);
        WritePart(Members, state.Name, new(run, statements) { UsesReceiver = printer._usesReceiver });
        WriteState(Members, state, contract: "", []);
        var value = _names.Take(name ?? "value");
        return Await(
            $"{state.Name}_Run({state.Create(this)}, {_context}).ConfigureAwait(false)",
            value,
            ResultName(name is null ? null : value, shape.Kind),
            shape.Location);
    }

    // A result without an authored variable takes the name of the operation.
    private string ResultName(string? value, string operation) => Name((value ?? LowerFirst(operation)) + "Result");

    private static void WriteState(List<string> members, SiteState state, string contract, IEnumerable<string> methods)
    {
        members.Add(Hidden);
        members.Add($"private readonly struct {state.Name}({state.Parameters}){contract}");
        members.Add("{");
        foreach (var member in state.Fields.Concat(methods))
        {
            members.Add("    " + member);
        }
        members.Add("}");
    }

    // The next part must not read what the synchronous steps of an asynchronous part write, so that part is a method.
    private string? EmitPart(SiteState site, SitePart part, string? name = null, string? resource = null)
    {
        if (part.Node is { } node && _synchronous.IsSynchronous(node))
        {
            if (part.Resource is { } slot)
            {
                Bind(slot, resource!);
            }

            return Visit(node, Admission.Walk, name);
        }

        if (CompilePart(site.Captures, part) is not { } method)
        {
            return null;
        }

        WritePart(Members, site.Name, method);
        var argument = resource is null ? "" : $"{Pass(part.Resource!, Use(resource), _owner)}, ";
        var value = _names.Take(name ?? LowerFirst(part.Name));
        return Await(
            $"{site.Name}_{part.Name}(site, {argument}{_context}).ConfigureAwait(false)",
            value,
            Name(value + "Result"),
            part.Location);
    }

    private string? WriteUsing(UsingNode node, SiteState site, string? name)
    {
        var type = node.Resource.Type;
        var acquire = new SitePart("Acquire", node.Acquire, type) { Location = node.Location };
        var resource = EmitPart(site, acquire, AuthorName(node.Resource) ?? "resource");
        if (resource is null or "")
        {
            return resource;
        }

        var body = new SitePart("Body", node.Body, node.Type) { Resource = node.Resource, Location = node.Location };
        var release = new SitePart("Release", node.Release?.Body, Unit)
        {
            Resource = node.Release?.Slot ?? node.Resource,
            Location = node.Location
        };
        return WriteCleanup(
            new(node, "Release.Body", node.Type, name),
            () => EmitPart(site, body, resource: resource),
            () => EmitPart(site, release, resource: resource));
    }

    // A failed cleanup reports the outcome of the body as well, so the scope records it.
    private string? WriteCleanup(CleanupShape shape, Func<string?> body, Func<string?> cleanup)
    {
        var owner = "__FoamPlanHolder.Site_" + shape.Node.Name;
        var nodes = $"{owner}.{shape.CleanupNode}, {owner}";
        Separate();
        var outcome = Local("cleanup", $"new {FoamType}CleanupState()");
        var join = StartJoin(shape.Name);
        var outer = _failure;
        Line("try");
        OpenBlock();
        _failure = failure => WriteFailure(outer, $"{outcome}.Observe({failure})");
        var value = body();
        _failure = outer;
        if (value is null)
        {
            return null;
        }

        Assign(join, value);
        CloseBlock();
        CatchFault(fault => $"{outcome}.Observe({fault});");
        Line("finally");
        OpenBlock();
        Line("try");
        OpenBlock();
        var context = _context;
        _context = Local("deferred", context + ".DeferCancellation()");
        _failure = failure => Line($"throw {FoamType}CleanupState.InvalidCleanup({failure}, {nodes});");
        var released = cleanup();
        _failure = outer;
        _context = context;
        if (released is null)
        {
            return null;
        }

        CloseBlock();
        CatchFault(fault => $"{outcome}.HandleException({fault}, {nodes});");
        CloseBlock();
        return FinishJoin(join, shape.Type);
    }

    private void CatchFault(Func<string, string> handle)
    {
        var fault = Name("exception");
        Line($"catch ({ExceptionType} {fault})");
        OpenBlock();
        Line(handle(fault));
        Line("throw;");
        CloseBlock();
    }

    private string? WriteProvide(ProvideNode node, SiteState site, string? name)
    {
        var acquire = new SitePart("Acquire", node.Resource, node.ResourceType) { Location = node.Location };
        var resource = EmitPart(site, acquire, "resource");
        if (resource is null or "")
        {
            return resource;
        }

        var outer = _context;
        // In a stack trace, an expression after the scope that has no line of its own takes this one.
        if (node.Location is { } authored)
        {
            Map(authored);
        }

        var scoped = Local(
            "scoped",
            $"{outer}.ProvideResource<{node.ResourceType}>({Use(resource)}, "
                + $"static () => __FoamPlanHolder.Site_{node.Name})");
        if (node.Location is not null)
        {
            Hide();
        }

        var body = new SitePart("Body", node.Body, node.Type) { Location = node.Location };
        _context = scoped;
        if (node.Cancellation is not { } translation)
        {
            var provided = EmitPart(site, body, name);
            _context = outer;
            // The body checked the token of its own context.
            _admitted = false;
            return provided;
        }

        var join = StartJoin(name);
        Line("try");
        OpenBlock();
        var value = EmitPart(site, body);
        _context = outer;
        if (value is null)
        {
            return null;
        }

        Assign(join, value);
        CloseBlock();
        var fault = Name("exception");
        Line($"catch (global::System.OperationCanceledException {fault})");
        OpenBlock();
        Line($"if (!{scoped}.IsOwnCancellation({fault}, {outer}))");
        OpenBlock();
        Line("throw;");
        CloseBlock();
        Separate();
        Line($"{outer}.CancellationToken.ThrowIfCancellationRequested();");
        if (node.CancellationLocation is { } location)
        {
            Map(location);
        }

        WriteFailure(Compute(translation));
        Hide();
        CloseBlock();
        return FinishJoin(join, node.Type);
    }

    // NodeTypes are the type arguments of the plan node, Type is the value type of the scope.
    private readonly record struct ScopeShape(
        LoweredNode Node,
        string Kind,
        string NodeTypes,
        string Type,
        LocationInfo? Location);

    // CleanupNode is the path from the plan node to its cleanup, Name the variable of the author.
    private readonly record struct CleanupShape(LoweredNode Node, string CleanupNode, string Type, string? Name);
}
