using System.Collections.Immutable;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using static Foam.Analyzers.Generators.PlanLowering;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Writes the compiled method of a lowered plan. A node without a compiled form returns null, which leaves the whole
/// composition on the runtime entry.
/// </summary>
internal sealed partial class CompiledMethodPrinter : LoweredVisitor<string?>
{
    private const string FoamType = "global::Foam.";
    private const string HiddenLine = "#line hidden";

    private readonly string _owner;
    private readonly string _caller;
    private readonly string _path;
    private readonly ISet<string> _helperNames;
    private readonly bool _hasUnderscoreMember;
    private readonly UniqueNames _names;
    private readonly ImmutableArray<Statement>.Builder _statements = ImmutableArray.CreateBuilder<Statement>();
    private readonly Dictionary<string, string> _bindings = [with(StringComparer.Ordinal)];
    private readonly HashSet<string> _readValues = [with(StringComparer.Ordinal)];

    // The admission of the node that is being visited and the name the author gave its value. A visit reads them
    // before it visits another node.
    private Admission _admission;
    private string? _name;
    private bool _admitted;

    /// <summary>
    /// Creates the printer of one composition.
    /// </summary>
    /// <param name="owner">The type that contains the compiled method.</param>
    /// <param name="caller">The operation that owns the authored calls.</param>
    /// <param name="path">The authored file.</param>
    /// <param name="helperNames">The generated members, which the locals must not hide.</param>
    /// <param name="hasUnderscoreMember">Whether an authored member is named <c>_</c>.</param>
    public CompiledMethodPrinter(
        string owner,
        string caller,
        string path,
        ISet<string> helperNames,
        bool hasUnderscoreMember)
    {
        _owner = owner;
        _caller = caller;
        _path = path;
        _helperNames = helperNames;
        _hasUnderscoreMember = hasUnderscoreMember;
        _names = new(helperNames);
        _names.Take("context");
        _synchronous = new();
    }

    public List<string> Members { get; private set; } = [];

    public List<CompiledSiteField> SiteFields { get; private set; } = [];

    /// <summary>
    /// Returns the statements of the method, or the default when a node has no compiled form.
    /// </summary>
    public ImmutableArray<string> Build(LoweredNode root, string type) => Build(Visit(root, Admission.Walk), type);

    private ImmutableArray<string> Build(string? value, string type)
    {
        if (value is null)
        {
            return default;
        }

        if (value.Length != 0)
        {
            Separate();
            Line($"return global::Foam.Flow.Ok<{type}>({Use(value)});");
        }
        return Statements();
    }

    public override string? VisitUnit(UnitNode node)
    {
        CheckCancellation(_admission);
        return $"default({Unit})";
    }

    public override string? VisitValue(ValueNode node)
    {
        var name = _name;
        CheckCancellation(_admission);
        var compute = node.Compute;
        return compute.Reads.Length == 1 && compute.Body == Read(compute.Reads[0])
            ? ReadLocal(compute.Reads[0])
            : Local(name ?? "value", Compute(compute));
    }

    public override string? VisitFail(FailNode node)
    {
        CheckCancellation(_admission);
        WriteFailure(Compute(node.Compute));
        return "";
    }

    public override string? VisitSequence(SequenceNode node)
    {
        var name = _name;
        CheckCancellation(_admission);
        if (node.IsAdmission)
        {
            return Visit(node.Second, Admission.Dispatch, name);
        }

        var value = Visit(node.First, Admission.Walk, AuthorName(node.Slot));
        if (value is null or "")
        {
            return value;
        }
        Bind(node.Slot, value);
        var inner =
            node.Kind == "Map" || node.Kind == "Then" && node.Second is FailNode ? Admission.Dispatch : Admission.Walk;
        var result = Visit(node.Second, inner, node.Kind == "Do" ? null : name);
        return node.Kind == "Do" && result is { Length: > 0 } ? value : result;
    }

    // The cast and the converted local only change the static type: the source writes the same code.
    public override string? VisitCast(CastNode node) => node.Source.Accept(this);

    public override string? VisitConverted(ConvertedNode node) => node.Source.Accept(this);

    private string? Visit(LoweredNode node, Admission admission, string? name = null)
    {
        _admission = admission;
        _name = name;
        return node.Accept(this);
    }

    private ImmutableArray<string> Statements()
        => _statements
            .Where(statement => statement.Local is not { } local || _readValues.Contains(local) == statement.IsRead)
            .Select(static statement => statement.Text)
            .ToImmutableArray();

    private void CheckCancellation(Admission admission, LocationInfo? location = null)
    {
        if (admission != Admission.Walk || _admitted)
        {
            return;
        }

        Separate();
        if (location is { } authored)
        {
            Map(authored);
        }

        Line($"{_context}.CancellationToken.ThrowIfCancellationRequested();");
        _admitted = true;
        if (location is not null)
        {
            Hide();
        }
    }

    // Awaits an operation and returns the local that holds its value. The result of an operation that can fail is
    // checked first.
    private string Await(string operation, string value, string? result, LocationInfo? location)
    {
        if (location is { } authored)
        {
            Map(authored);
        }

        var local = Identifier(value);
        if (result is null)
        {
            _statements.Add(new(Indent($"var {local} = (await {operation}).Value;"), local));
            _statements.Add(new(Indent(Discard($"(await {operation}).Value")), local, IsRead: false));
            Hide();
        }
        else
        {
            Line($"var {result} = await {operation};");
            if (location is not null)
            {
                Hide();
            }

            PropagateFailure(result);
            _statements.Add(new(Indent($"var {local} = {result}.Value;"), local));
        }
        _admitted = false;
        return local;
    }

    // A discard in a deconstruction declaration cannot bind to an authored member named '_'.
    private string Discard(string expression)
        => _hasUnderscoreMember ? $"var (_, _) = ({expression}, 0);" : $"_ = {expression};";

    private void Bind(Slot slot, string value) => _bindings[slot.Field] = value;

    private string Use(string value)
    {
        _readValues.Add(value);
        return value;
    }

    private string ReadLocal(Slot slot)
    {
        var storage = slot.Tuple ?? slot;
        var read = _bindings.TryGetValue(storage.Field, out var value) ? Use(value) : _captures!.Read(storage);
        return read + slot.Item;
    }

    private string Compute(ScopedCompute compute)
    {
        var expression = compute.Body;
        if (compute.UsesReceiver)
        {
            // The compiled method is a member of the composition, a method of a site reads the receiver from that site.
            expression = _captures is null
                ? expression.Substring(ScopedCompute.Receiver.Length)
                : ReadReceiver() + "." + expression.Substring(ScopedCompute.Receiver.Length);
        }
        if (compute.ReadsPrivateInputs)
        {
            var receiver = _captures is null ? "this" : ReadReceiver();
            expression = expression.Replace(ScopedCompute.Receiver + "__FoamInput", receiver + ".__FoamInput");
        }
        foreach (var slot in compute.Reads)
        {
            expression = expression.Replace(Read(slot), ReadLocal(slot));
        }
        return expression;
    }

    private void Line(string statement)
    {
        _statements.Add(new(Indent(statement)));
        _admitted = false;
    }

    // An empty line sets an operation apart from the one before it in the same block.
    private void Separate()
    {
        for (var i = _statements.Count - 1; i >= 0; i--)
        {
            var text = _statements[i].Text;
            if (text.StartsWith("#", StringComparison.Ordinal))
            {
                continue;
            }

            if (text.Length != 0
                && !text.EndsWith("{", StringComparison.Ordinal)
                && !text.EndsWith(":", StringComparison.Ordinal))
            {
                _statements.Add(new(""));
            }
            return;
        }
    }

    // Source directives do not execute and do not invalidate a preceding admission check.
    private void Map(LocationInfo location)
        => Directive(FormattableString.Invariant($"#line {location.Line} \"{LineDirectiveFile(_path)}\""));

    private void Hide() => Directive(HiddenLine);

    private void Directive(string text)
    {
        if (_statements.Count == 0 || _statements[_statements.Count - 1].Text != text)
        {
            _statements.Add(new(text));
        }
    }

    private string Name(string name) => Identifier(_names.Take(name));

    private string Local(string name, string expression)
    {
        var local = Name(name);
        Line($"var {local} = {expression};");
        return local;
    }

    // The method is async, so await is a keyword in it as well.
    private static string Identifier(string name) => name == "await" ? "@await" : CSharpIdentifier.Escape(name);

    // Generated variables start with two underscores. The author does not name a discarded value.
    private static string? AuthorName(Slot slot)
    {
        var name = slot.Name.TrimStart('@');
        return name == "_" || name.StartsWith("__", StringComparison.Ordinal) ? null : name;
    }

    private enum Admission
    {
        Walk,
        Dispatch
    }

    // A statement with a local is only written when the method does, or does not, read that local.
    private readonly record struct Statement(string Text, string? Local = null, bool IsRead = true);
}
