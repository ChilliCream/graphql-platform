using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace Foam;

internal sealed class PlanExplainVisitor : PlanVisitor
{
    // Render names after traversal, so a later collision also qualifies earlier entries.
    private readonly List<(int Depth, Func<string> Text)> _lines = [];
    private readonly PlanExplainNames _names = new();
    private readonly UnboundReadsVisitor _reads = new();
    private readonly PlanExplainChildVisitor _children = new();
    private HashSet<PlanNode> _describedPlans = [with(ReferenceEqualityComparer.Instance)];
    private HashSet<string> _authoredNames = [with(StringComparer.Ordinal)];
    private ImmutableDictionary<ParameterNode, PlanExplainBinding> _bindings =
        ImmutableDictionary.Create<ParameterNode, PlanExplainBinding>(ReferenceEqualityComparer.Instance);
    private int _depth;
    private int _blockStart;
    private string? _assignment;
    private string? _resultName;
    private bool _isTail;

    internal string Explain<TRoot, TResult>(PlanNode<TRoot, TResult> root, Type step, ParameterInfo[] inputs)
    {
        _names.Add(step);
        foreach (var input in inputs)
        {
            _names.Add(input.ParameterType);
        }

        Append(() => $"{_names.Format(step)}({string.Join(", ", inputs.Select(FormatInput))})");
        _depth++;
        AppendType("returns: ", typeof(TResult));
        if (step.GetCustomAttribute<StepContractAttribute>() is { } contract)
        {
            AppendTypes("can fail with", contract.Errors);
            if (inputs.Any(static input =>
                    input.ParameterType.IsGenericType
                    && input.ParameterType.GetGenericTypeDefinition() == typeof(IStep<>)
                ))
            {
                WriteWrappedErrors(contract.HandledChildErrors);
            }

            if (contract.HasOpenErrors)
            {
                Append("can fail with: errors that Foam does not know");
            }
        }

        if (root.LeafContract is { } leaf)
        {
            WriteContract(leaf, []);
            if (leaf.DispatchedChildInput >= 0)
            {
                Append("run the wrapped step");
            }
        }
        else
        {
            _lines.Add((0, static () => ""));
            _blockStart = _lines.Count;
            _describedPlans.Add(root);
            _authoredNames = new PlanExplainVariables().GetNames(root);
            foreach (var input in inputs)
            {
                if (input.Name is { } name)
                {
                    _authoredNames.Add(name);
                }
            }

            WriteNode(root, assignment: null, tail: true);
        }

        return FormatLines();
    }

    protected internal override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
    {
        if (node.IsPrivateComposition && node.Plan is { } body)
        {
            var previous = (_bindings, _authoredNames);
            if (node is not CompositionCallNode<TRoot, TStep, TResult> { RewrittenPlan: not null })
            {
                _bindings = _bindings.Clear();
                _authoredNames = new PlanExplainVariables().GetNames(body);
            }
            WriteNode(body, _assignment, _isTail);
            (_bindings, _authoredNames) = previous;
            return node;
        }

        var contract = node.Contract;
        if (contract is { DispatchedChildInput: >= 0 })
        {
            Append($"{Assignment}run the wrapped step");
            _depth++;
            WriteChildren(node.ParametersRead);
            _depth--;
            return node;
        }

        AppendType(Assignment, contract?.StepType ?? typeof(TStep), Uses(node.ParametersRead));
        _depth++;
        WriteContract(contract, node.DeclaredErrors);
        WriteChildren(node.ParametersRead);
        if (node.Plan is { LeafContract: null } callee)
        {
            if (_describedPlans.Add(callee))
            {
                Append("steps:");
                if (node is CompositionCallNode<TRoot, TStep, TResult> { RewrittenPlan: not null })
                {
                    WriteNested(callee, tail: true);
                }
                else
                {
                    var previous = (_bindings, _authoredNames);
                    _bindings = _bindings.Clear();
                    _authoredNames = new PlanExplainVariables().GetNames(callee);
                    WriteNested(callee, tail: true);
                    (_bindings, _authoredNames) = previous;
                }
            }
            else
            {
                Append("steps: see above");
            }
        }

        _depth--;
        return node;
    }

    protected internal override PlanNode VisitThen<TRoot, TSource, TResult>(ThenNode<TRoot, TSource, TResult> node)
    {
        WriteSequence(node.Source, node.Continuation);
        return node;
    }

    protected internal override PlanNode VisitMap<TRoot, TSource, TResult>(MapNode<TRoot, TSource, TResult> node)
    {
        WriteSequence(node.Source, node.Selector);
        return node;
    }

    protected internal override PlanNode VisitDo<TRoot, TSource, TAction>(DoNode<TRoot, TSource, TAction> node)
    {
        var name = _assignment ?? AvailableName(AuthoredName(node.Action.Parameter));
        _resultName = WriteSequence(node.Source, node.Action, name, assignment: null, tail: false);
        return node;
    }

    protected internal override PlanNode VisitOk<TRoot, TResult>(OkNode<TRoot, TResult> node)
    {
        if (node.Expression is { } expression)
        {
            Visit(expression);
        }
        else if (_assignment is null && typeof(TResult) == typeof(Unit) && node.Compute is null)
        {
            Append("continue");
        }
        else
        {
            var kind = node.Compute is null ? "a constant " : "a computed ";
            var prefix = _assignment is null && _isTail ? "return " : Assignment;
            AppendType(prefix + kind, typeof(TResult), Uses(node.ParametersRead));
        }

        return node;
    }

    protected internal override PlanNode VisitFail<TRoot, TResult>(FailNode<TRoot, TResult> node)
    {
        Append($"fail{Uses(node.ParametersRead)}");
        return node;
    }

    protected internal override PlanNode VisitInvoke<TRoot, TResult>(InvokeNode<TRoot, TResult> node)
    {
        Append($"{Assignment}a deferred step:");
        WriteNested(node.Child);
        return node;
    }

    protected internal override PlanNode VisitConditional<TRoot, TResult>(ConditionalNode<TRoot, TResult> node)
    {
        WriteSource(node.Test, name: null);
        Append($"if{Uses(node.Test)}");
        WriteNested(node.IfTrue, _assignment, _isTail);
        Append("else");
        WriteNested(node.IfFalse, _assignment, _isTail);
        return node;
    }

    protected internal override PlanNode VisitSwitch<TRoot, TTest, TResult>(SwitchNode<TRoot, TTest, TResult> node)
    {
        WriteSource(node.Value, name: null);
        Append($"one of{Uses(node.Value)}");
        _depth++;
        var indexed = typeof(TTest) == typeof(int) && !node.Cases.IsEmpty;
        for (var i = 0; i < node.Cases.Length; i++)
        {
            var @case = node.Cases[i];
            indexed &= @case.Test is int index && index == i;
            Append($"case {(i + 1).ToString(CultureInfo.InvariantCulture)}");
            WriteNested(@case.Body, _assignment, _isTail);
        }

        // A generated switch uses arm indexes and a computed fallthrough with no reads.
        if (!indexed
            || node.DefaultBody is not OkNode<TRoot, TResult> { Compute: not null, ParametersRead.IsEmpty: true })
        {
            Append("otherwise");
            WriteNested(node.DefaultBody, _assignment, _isTail);
        }

        _depth--;
        return node;
    }

    protected internal override PlanNode VisitOrElse<TRoot, TResult>(OrElseNode<TRoot, TResult> node)
    {
        var start = BeginHandlerGroup();
        WriteNode(node.Source, _assignment, _isTail);
        var authored = AuthoredName(node.Handler.Parameter);
        var name = AvailableName(authored);
        Append(name == authored ? "on failure" : $"on failure ({name})");
        var handler = BeginBlock();
        WriteBound(node.Handler, new(name is null ? [] : [name], []), _assignment, _isTail);
        EndBlock(handler);
        EndHandlerGroup(start);
        return node;
    }

    protected internal override PlanNode VisitForEach<TRoot, TItem, TResult>(ForEachNode<TRoot, TItem, TResult> node)
    {
        WriteSource(node.Source, name: null);
        WriteLoopBody(node.Source, node.Body, "in order");
        return node;
    }

    protected internal override PlanNode VisitParallelForEach<TRoot, TItem, TResult>(
        ParallelForEachNode<TRoot, TItem, TResult> node)
    {
        WriteSource(node.Source, name: null);
        WriteSource(node.MaxDegreeOfParallelism, name: null);
        WriteLoopBody(node.Source, node.Body, "several at the same time");
        return node;
    }

    protected internal override PlanNode VisitWhenAll<TRoot, TFirst, TSecond>(WhenAllNode<TRoot, TFirst, TSecond> node)
    {
        WriteConcurrent(node.First, node.Second);
        return node;
    }

    protected internal override PlanNode VisitWhenAll<TRoot, TFirst, TSecond, TThird>(
        WhenAllNode<TRoot, TFirst, TSecond, TThird> node)
    {
        WriteConcurrent(node.First, node.Second, node.Third);
        return node;
    }

    protected internal override PlanNode VisitWhenAll<TRoot, TFirst, TSecond, TThird, TFourth>(
        WhenAllNode<TRoot, TFirst, TSecond, TThird, TFourth> node)
    {
        WriteConcurrent(node.First, node.Second, node.Third, node.Fourth);
        return node;
    }

    protected internal override PlanNode VisitValidate<TRoot, TValues>(ValidateNode<TRoot, TValues> node)
    {
        Append($"{Assignment}all of these, collecting their errors");
        foreach (var branch in node.Branches)
        {
            branch.Accept(this);
        }

        return node;
    }

    protected internal override ValidateBranch<TRoot, TValues> VisitValidateBranch<TRoot, TValues, T>(
        ValidateBranch<TRoot, TValues, T> branch)
    {
        WriteIndependentBranch(branch.Body);
        return branch;
    }

    protected internal override PlanNode VisitFinally<TRoot, TResult>(FinallyNode<TRoot, TResult> node)
    {
        var start = BeginHandlerGroup();
        Visit(node.Body);
        Append("at the end, always");
        WriteNested(node.Cleanup);
        EndHandlerGroup(start);
        return node;
    }

    protected internal override PlanNode VisitUsing<TRoot, TResource, TResult>(
        UsingNode<TRoot, TResource, TResult> node)
    {
        var name = AvailableName(AuthoredName(node.Body.Parameter) ?? "resource");
        var binding = new PlanExplainBinding([name], []);
        WriteNode(node.Acquire, name);
        Append($"{Assignment}using {name}");
        var start = BeginBlock();
        WriteBound(node.Body, binding, assignment: null, _assignment is null && _isTail);
        Append("at the end, always");
        var release = BeginBlock();
        WriteBound(node.Release, binding, assignment: null, tail: false);
        EndBlock(release);
        EndBlock(start);
        return node;
    }

    protected internal override PlanNode VisitProvide<TRoot, TResource, TResult>(
        ProvideNode<TRoot, TResource, TResult> node)
    {
        WriteSource(node.Resource, name: null);
        AppendType(Assignment + "with ", typeof(TResource), " in scope");
        var start = BeginBlock();
        WriteNode(node.Body, assignment: null, _assignment is null && _isTail);
        if (node.OnCancellation is not null)
        {
            Append("on cancellation");
            _depth++;
            Append($"fail{Uses(node.ParametersRead)}");
            _depth--;
        }

        EndBlock(start);
        return node;
    }

    private string Assignment => _assignment is null ? "" : $"{_assignment} = ";

    private void WriteWrappedErrors(Type[] handled)
    {
        const string label = "can fail with: errors of the wrapped step";
        if (handled.Length == 0)
        {
            Append(label);
        }
        else if (!handled.Contains(typeof(object)))
        {
            foreach (var error in handled)
            {
                _names.Add(error);
            }

            Append(() => $"{label}, except {string.Join(", ", handled.Select(_names.Format))}");
        }
    }

    private void WriteContract(CallContract? contract, ImmutableArray<Type> errors)
    {
        if (contract is null)
        {
            AppendTypes("can fail with", errors);
            Append("conditions, errors and services: unknown");
            return;
        }

        foreach (var input in contract.InputConditions)
        {
            AppendNames("requires", input.Requires, $" on {input.Input}");
            AppendNames("establishes", input.Ensures, $" on {input.Input}");
        }

        AppendNames(
            contract.RequiresResult,
            static names =>
                string.Format(
                    CultureInfo.CurrentCulture,
                    FoamResources.PlanExplainVisitor_WriteContract_RequiresResult,
                    names));
        AppendNames("establishes", contract.EnsuresResult, " on the result");
        AppendNames("needs in scope", contract.RequiresScope.AddRange(contract.RequiresResources));
        AppendNames("can use from scope", contract.OptionalResources);
        AppendTypes("can fail with", errors);

        var services = contract.Services;
        var complete = contract.HasCompleteServices;
        if (contract.LeafPlan is { } leafPlan)
        {
            var leaf = leafPlan().LeafContract;
            if (leaf is not null)
            {
                services = services.AddRange(leaf.Services);
            }

            complete = leaf is { HasCompleteServices: true, DispatchedChildInput: < 0 };
        }

        AppendTypes("services", services.Distinct());
        if (!complete)
        {
            Append("services: not all known");
        }
    }

    private void WriteChildren(ImmutableArray<ParameterNode> reads)
    {
        foreach (var child in FindChildren(reads))
        {
            child.IsShown = true;
            Append("wraps:");
            WriteNested(child.Child, tail: true);
        }
    }

    private ImmutableArray<PlanExplainDeferred> FindChildren(IEnumerable<ParameterNode> parameters)
        => [
            .. parameters
                .SelectMany(parameter => _bindings.TryGetValue(parameter, out var binding) ? binding.Children : [])
                .Distinct()
        ];

    private void WriteSequence<TRoot, TSource, TResult>(
        PlanNode<TRoot, TSource> source,
        LambdaNode<TRoot, TSource, TResult> continuation)
        => WriteSequence(
            source,
            continuation,
            AvailableName(AuthoredName(continuation.Parameter)),
            _assignment,
            _isTail);

    private string? WriteSequence<TRoot, TSource, TResult>(
        PlanNode<TRoot, TSource> source,
        LambdaNode<TRoot, TSource, TResult> continuation,
        string? name,
        string? assignment,
        bool tail)
    {
        source = UnwrapValue(source);
        if (_children.ReadChild(source) is { } child)
        {
            // An Invoke produces a value. Do not show its work as executed unless a call consumes it.
            var deferred = new PlanExplainDeferred(child);
            var start = _lines.Count;
            var earlierPlans = new HashSet<PlanNode>(_describedPlans, ReferenceEqualityComparer.Instance);
            WriteBound(continuation, new(name is null ? [] : [name], [deferred]), assignment, tail);
            if (!deferred.IsShown)
            {
                WriteDeferredSource(source, name, start, earlierPlans);
            }

            return name;
        }

        var reads = source.NodeType == PlanNodeType.Ok ? ReadNames(source) : ["the results above"];
        var children =
            source.NodeType == PlanNodeType.Ok
                ? FindChildren(_reads.GetReads(source).Select(static read => read.Variable))
                : [];
        name = WriteSource(source, name);
        WriteBound(continuation, new(name is null ? reads : [name], children), assignment, tail);
        return name;
    }

    private void WriteDeferredSource(PlanNode source, string? name, int start, HashSet<PlanNode> earlierPlans)
    {
        var end = _lines.Count;
        var laterPlans = _describedPlans;
        _describedPlans = earlierPlans;
        WriteNode(source, name);
        _describedPlans = laterPlans;
        var lines = _lines.GetRange(end, _lines.Count - end);
        _lines.RemoveRange(end, lines.Count);
        _lines.InsertRange(start, lines);
    }

    private string? WriteSource<TRoot, TResult>(PlanNode<TRoot, TResult> source, string? name)
    {
        source = UnwrapValue(source);
        return name is not null || source.NodeType != PlanNodeType.Ok ? WriteNode(source, name) : null;
    }

    private void WriteBound<TRoot, TInput, TResult>(
        LambdaNode<TRoot, TInput, TResult> lambda,
        PlanExplainBinding binding,
        string? assignment,
        bool tail)
    {
        var previous = _bindings;
        _bindings = _bindings.SetItem(lambda.Parameter, binding);
        WriteNode(lambda.Body, assignment, tail);
        _bindings = previous;
    }

    private void WriteLoopBody<TRoot, TItem, TResult>(
        PlanNode<TRoot, IEnumerable<TItem>> source,
        LambdaNode<TRoot, TItem, TResult> body,
        string order)
    {
        var item = AvailableName(AuthoredName(body.Parameter) ?? "item");
        Append($"{Assignment}for each {item}, {order}{Uses(source)}");
        var start = BeginBlock();
        WriteBound(body, new([item], []), assignment: null, tail: false);
        EndBlock(start);
    }

    private void WriteConcurrent(params ReadOnlySpan<PlanNode> branches)
    {
        Append($"{Assignment}at the same time");
        foreach (var branch in branches)
        {
            WriteIndependentBranch(branch);
        }
    }

    private void WriteIndependentBranch(PlanNode node)
    {
        var start = _lines.Count;
        WriteNested(node);
        var depth = _depth + 1;
        var seen = false;
        for (var i = start; i < _lines.Count; i++)
        {
            if (_lines[i].Depth == depth)
            {
                if (seen)
                {
                    for (var j = start; j < _lines.Count; j++)
                    {
                        var line = _lines[j];
                        _lines[j] = (line.Depth + 1, line.Text);
                    }

                    _lines.Insert(start, (depth, static () => "group:"));
                    return;
                }

                seen = true;
            }
        }
    }

    private int BeginHandlerGroup()
    {
        if (_lines.Count == _blockStart)
        {
            return -1;
        }

        Append("group:");
        return BeginBlock();
    }

    private void EndHandlerGroup(int start)
    {
        if (start >= 0)
        {
            EndBlock(start);
        }
    }

    private int BeginBlock()
    {
        var previous = _blockStart;
        _blockStart = _lines.Count;
        _depth++;
        return previous;
    }

    private void EndBlock(int previous)
    {
        _depth--;
        _blockStart = previous;
    }

    private void WriteNested(PlanNode node, string? assignment = null, bool tail = false)
    {
        var start = BeginBlock();
        WriteNode(node, assignment, tail);
        EndBlock(start);
    }

    private string? WriteNode(PlanNode node, string? assignment, bool tail = false)
    {
        var previous = (_assignment, _isTail, _resultName);
        (_assignment, _isTail, _resultName) = (assignment, tail && assignment is null, assignment);
        Visit(node);
        var name = _resultName;
        (_assignment, _isTail, _resultName) = previous;
        return name;
    }

    private string Uses<TRoot, TResult>(PlanNode<TRoot, TResult> source)
        => UseNames(UnwrapValue(source).NodeType == PlanNodeType.Ok ? ReadNames(source) : ["the results above"]);

    private string Uses(ImmutableArray<ParameterNode> parameters)
        => UseNames([.. parameters.SelectMany(parameter => ReadNames(parameter)).Distinct(StringComparer.Ordinal)]);

    private static string UseNames(ImmutableArray<string> names)
        => names.IsEmpty ? "" : $" (uses {string.Join(", ", names)})";

    private ImmutableArray<string> ReadNames(PlanNode source)
        => [.. _reads.GetReads(source).SelectMany(read => ReadNames(read.Variable)).Distinct(StringComparer.Ordinal)];

    private ImmutableArray<string> ReadNames(ParameterNode parameter)
        => _bindings.TryGetValue(parameter, out var binding) ? binding.Names
        : AuthoredName(parameter) is { } name ? [name] : [];

    [return: NotNullIfNotNull(nameof(name))]
    private string? AvailableName(string? name)
    {
        if (name is null || !IsBoundName(name))
        {
            return name;
        }

        for (var suffix = 2; ; suffix++)
        {
            var candidate = name + suffix.ToString(CultureInfo.InvariantCulture);
            if (!_authoredNames.Contains(candidate) && !IsBoundName(candidate))
            {
                return candidate;
            }
        }
    }

    private bool IsBoundName(string name) => _bindings.Values.Any(binding => binding.Names.Contains(name));

    private static string? AuthoredName(ParameterNode parameter)
        => parameter.Name == "_" || parameter.Name.StartsWith("__", StringComparison.Ordinal) ? null : parameter.Name;

    private static PlanNode<TRoot, TResult> UnwrapValue<TRoot, TResult>(PlanNode<TRoot, TResult> source)
    {
        while (source is OkNode<TRoot, TResult> { Expression: { } expression })
        {
            source = expression;
        }

        return source;
    }

    private string FormatInput(ParameterInfo parameter) => $"{_names.Format(parameter.ParameterType)} {parameter.Name}";

    private void AppendNames(string label, ImmutableArray<string> names, string suffix = "")
        => AppendNames(names, text => $"{label}: {text}{suffix}");

    private void AppendNames(ImmutableArray<string> names, Func<string, string> format)
    {
        if (!names.IsDefaultOrEmpty)
        {
            foreach (var name in names)
            {
                _names.Add(name);
            }

            Append(() => format(string.Join(", ", names.Select(_names.Format))));
        }
    }

    private void AppendTypes(string label, IEnumerable<Type> types)
    {
        var names = types.ToArray();
        if (names.Length > 0)
        {
            foreach (var name in names)
            {
                _names.Add(name);
            }

            Append(() => $"{label}: {string.Join(", ", names.Select(_names.Format))}");
        }
    }

    private void AppendType(string prefix, Type type, string suffix = "")
    {
        _names.Add(type);
        Append(() => prefix + _names.Format(type) + suffix);
    }

    private void Append(string line) => Append(() => line);

    private void Append(Func<string> line) => _lines.Add((_depth, line));

    private string FormatLines()
    {
        var text = new StringBuilder();
        foreach (var (depth, line) in _lines)
        {
            if (text.Length > 0)
            {
                text.Append('\n');
            }

            text.Append(' ', 2 * depth).Append(line());
        }

        return text.ToString();
    }
}
