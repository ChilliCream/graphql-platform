using System.Collections.Immutable;
using System.Globalization;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

internal sealed partial class CompiledMethodPrinter
{
    private const string ValueTaskType = "global::System.Threading.Tasks.ValueTask";

    private readonly SiteCaptures? _captures;
    private bool _usesReceiver;

    private CompiledMethodPrinter(CompiledMethodPrinter parent, SiteCaptures captures)
        : this(parent._owner, parent._caller, parent._path, parent._helperNames, parent._hasUnderscoreMember)
    {
        _names.Take("site");
        _names.Take("self");
        Members = parent.Members;
        SiteFields = parent.SiteFields;
        _captures = captures;
        _synchronous = parent._synchronous;
        _isPart = true;
    }

    public override string? VisitWhenAll(WhenAllNode node)
    {
        var parts = new SitePart[node.Branches.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            var name = TupleItems.BranchNames[i];
            parts[i] = new(
                char.ToUpperInvariant(name[0]) + name.Substring(1),
                node.Branches[i].Body,
                node.Branches[i].Type);
        }

        return EmitSite(
            node,
            new("WhenAll", string.Join(", ", node.Branches.Select(static branch => branch.Type)), node.Location),
            parts);
    }

    // The runtime starts the parts of a concurrent operator, so they are methods behind an interface.
    private string? EmitSite(LoweredNode node, SiteShape shape, SitePart[] parts)
    {
        var (admission, name) = (_admission, _name);
        var state = new SiteState("__FoamSite_" + node.Name, _owner, new());
        var methods = new List<CompiledPart>();
        foreach (var part in parts)
        {
            if (CompilePart(state.Captures, part) is not { } method)
            {
                return null;
            }
            methods.Add(method);
        }

        foreach (var method in methods)
        {
            WritePart(Members, state.Name, method);
        }

        var contract = InterfaceName($"{FoamType}IAsync{shape.Operation}Operations<{shape.TypeArguments}>", _owner);
        WriteState(Members, state, " : " + contract, parts.Select(part => Forward(state, part)));
        return InvokeSite(state, shape, admission, name);
    }

    private static string Forward(SiteState state, SitePart part)
    {
        var (parameters, arguments) = part.Resource is { } resource
            ? ($"{resource.Type} resource, {SiteContext}", "this, resource, context")
            : (SiteContext, "this, context");
        return $"public {PartType(part.Type)} {part.Name}({parameters}) => {state.Name}_{part.Name}({arguments});";
    }

    private static void WritePart(List<string> members, string name, CompiledPart part)
    {
        var parameters = part.Part.Resource is { } resource ? $", {resource.Type} resource" : "";
        members.Add(NoInlining);
        members.Add(
            $"private static async {PartType(part.Part.Type)} {name}_{part.Part.Name}({name} site{parameters}, {SiteContext})");
        members.Add("{");
        members.Add(HiddenLine);
        if (part.UsesReceiver)
        {
            members.Add("    var self = site.Receiver;");
        }
        foreach (var line in part.Statements)
        {
            members.Add(line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) ? line : "    " + line);
        }
        members.Add("#line default");
        members.Add("}");
    }

    private static string PartType(string type) => $"{ValueTaskType}<{FoamType}Result<{type}>>";

    private string ReadReceiver()
    {
        if (_captures is null)
        {
            return "this";
        }

        _usesReceiver = true;
        return "self";
    }

    private CompiledPart? CompilePart(SiteCaptures captures, SitePart part)
    {
        var child = new CompiledMethodPrinter(this, captures);
        if (part.Resource is { } resource)
        {
            child.Bind(resource, child._names.Take("resource"));
        }

        if (part.Node is { } node)
        {
            var statements = child.Build(node, part.Type);
            return statements.IsDefault ? null : new(part, statements) { UsesReceiver = child._usesReceiver };
        }

        child.CheckCancellation(Admission.Walk, part.Location);
        if (part.Location is { } location)
        {
            child.Map(location);
        }

        child.Line("return await context.Runtime.ReleaseResourceAsync(resource, context).ConfigureAwait(false);");
        return new(part, child.Statements());
    }

    private string? InvokeSite(SiteState state, SiteShape shape, Admission admission, string? name)
    {
        CheckCancellation(admission, shape.Location);
        var operands = "";
        if (shape.Loop is { } loop)
        {
            if (ReadOperands(loop) is not { } read)
            {
                return null;
            }
            operands = read;
        }

        var operations = Local("operations", state.Create(this));
        var value = _names.Take(name ?? "value");
        return Await(
            $"context.Runtime.Run{shape.Operation}Async<{state.Name}, {shape.TypeArguments}>"
                + $"({operations}, {operands}context).ConfigureAwait(false)",
            value,
            ResultName(name is null ? null : value, shape.Operation),
            shape.Location);
    }

    // The type arguments are those of the operations and, after the site, of the runtime method.
    private sealed record SiteShape(string Operation, string TypeArguments, LocationInfo? Location)
    {
        // The loop of a ParallelForEach site, whose operands its parent evaluates.
        public ParallelForEachNode? Loop { get; init; }
    }

    // A part without a node disposes the resource.
    private sealed record SitePart(string Name, LoweredNode? Node, string Type)
    {
        public Slot? Resource { get; init; }
        public LocationInfo? Location { get; init; }
    }

    private sealed record CompiledPart(SitePart Part, ImmutableArray<string> Statements)
    {
        public bool UsesReceiver { get; init; }
    }

    private sealed record SiteState(string Name, string Owner, SiteCaptures Captures)
    {
        public string Parameters
            => string.Join(
                ", ",
                Captures
                    .Slots.Select(static pair => $"{pair.Key.CaptureType} {pair.Value}")
                    .Prepend($"{Owner} receiver"));

        public IEnumerable<string> Fields
            => Captures
                .Slots.Select(static pair =>
                    $"internal readonly {pair.Key.CaptureType} {pair.Value}Value = {pair.Value};"
                )
                .Prepend($"internal readonly {Owner} Receiver = receiver;");

        public string Create(CompiledMethodPrinter printer)
        {
            var values = Captures.Slots.Keys.Select(slot => Pass(slot, printer.ReadLocal(slot), Owner));
            return $"new {Name}({string.Join(", ", values.Prepend(printer.ReadReceiver()))})";
        }
    }

    private sealed class SiteCaptures
    {
        public Dictionary<Slot, string> Slots { get; } = [];

        public string Read(Slot slot)
        {
            if (!Slots.TryGetValue(slot, out var name))
            {
                name = "capture" + Slots.Count.ToString(CultureInfo.InvariantCulture);
                Slots.Add(slot, name);
            }
            return "site." + name + "Value";
        }
    }
}
