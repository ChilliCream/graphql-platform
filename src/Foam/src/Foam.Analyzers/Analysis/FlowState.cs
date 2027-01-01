using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Mutable state of one path. Only conditional flow forks the evidence table.
/// </summary>
internal sealed class FlowState(EquatableArray<ValueWrite> writes)
{
    private Dictionary<ValueReference, Binding> _bindings = [];

    // C# evaluates a condition once, so every path after it reads the same variables.
    private Dictionary<ValueReference, Binding> _conditionVariables = [];
    private readonly Dictionary<FlowValue, HashSet<string>> _facts = [];
    private List<(ValueReference Variable, Binding? Previous)>? _changes;
    private HashSet<PendingResultCheck>? _resultChecks;

    public IEnumerable<PendingResultCheck> ResultChecks => _resultChecks ?? Enumerable.Empty<PendingResultCheck>();

    public bool HasResultChecks => _resultChecks is { Count: > 0 };

    private IReadOnlyList<(FlowState State, FlowResult Result)>? _paths;
    private FlowValue? _joinedValue;

    public LocationInfo? PathStart { get; set; }

    public void RecordPaths(IReadOnlyList<(FlowState State, FlowResult Result)> paths, FlowValue joinedValue)
    {
        _paths = paths;
        _joinedValue = joinedValue;
    }

    public (LocationInfo? Start, LocationInfo? End) FindUncheckedPath(FlowValue? value, string fact)
    {
        if (value is not null && _paths is not null)
        {
            foreach (var (path, result) in _paths)
            {
                var isResult = value.Identity == _joinedValue?.Identity;
                var candidate = isResult ? result.Value : value;
                if (result.CanSucceed
                    && !candidate.HasUnknownFacts
                    && !path.Has(candidate, fact)
                    && (isResult || path.Knows(candidate)))
                {
                    var inner = path.FindUncheckedPath(candidate, fact);
                    return (inner.Start ?? path.PathStart, inner.End ?? result.SuccessEnd);
                }
            }
        }
        return (PathStart, null);
    }

    private bool Knows(FlowValue value)
        => _facts.ContainsKey(value.Identity)
        || _bindings.Values.Any(binding => binding.Value.Identity == value.Identity);

    public ChildCallCount ChildCalls { get; private set; }

    public void VisitChild()
        => ChildCalls = ChildCalls is ChildCallCount.None or ChildCallCount.Unknown
            ? ChildCallCount.Once
            : ChildCallCount.Invalid;

    public void InvalidateChildCalls() => ChildCalls = ChildCallCount.Invalid;

    public void VisitUnknownChild()
    {
        if (ChildCalls == ChildCallCount.None)
        {
            ChildCalls = ChildCallCount.Unknown;
        }
    }

    public void AddInput(string name, FlowValue value)
    {
        var key = new ValueReference("this." + name);
        var binding = new Binding(value, IsWritten(key, value));
        _bindings[new(name)] = binding;
        _bindings[key] = binding;
    }

    public void AddParameter(ValueReference parameter, FlowValue value)
        => _bindings[parameter] = new(value, IsWritten(parameter, value));

    public BindingScope EnterScope() => new(this, _changes?.Count ?? 0);

    // Bindings are lexical. Evidence about an existing value survives leaving a lambda.
    public readonly struct BindingScope(FlowState state, int start) : IDisposable
    {
        public void Dispose()
        {
            if (state._changes is not { } changes)
            {
                return;
            }
            for (var i = changes.Count - 1; i >= start; i--)
            {
                var (variable, previous) = changes[i];
                if (previous is null)
                {
                    state._bindings.Remove(variable);
                }
                else
                {
                    state._bindings[variable] = previous;
                }
            }
            changes.RemoveRange(start, changes.Count - start);
        }
    }

    /// <summary>
    /// Binds the variable that the operation declares, if it declares one.
    /// </summary>
    public void Bind(PlanOperationInfo operation, FlowValue value, int index = 0)
    {
        if (operation.Syntax is { } syntax && index < syntax.Locals.Count)
        {
            Bind(syntax.Locals[index], value);
        }
    }

    public void Bind(PlanLocalDeclarationInfo local, FlowValue value)
    {
        var variable = local.Reference;
        if (local.ParameterType is { } parameter
            && (parameter.ContainsDynamic || value.StaticType is { ContainsDynamic: true }))
        {
            value = value.WithParameterType(parameter);
        }
        _bindings.TryGetValue(variable, out var previous);
        (_changes ??= []).Add((variable, previous));
        _bindings[variable] = new(value, IsWritten(variable, value));
    }

    public void BindConditionVariable(PlanLocalDeclarationInfo local, FlowValue value)
        => _conditionVariables[local.Reference] = new(value, IsWritten(local.Reference, value));

    public FlowValue? Lookup(ValueReference? variable)
        => variable is { } key
        && (_bindings.TryGetValue(key, out var binding) || _conditionVariables.TryGetValue(key, out binding))
            ? binding.IsWritten
                ? binding.Value.Replace()
                : binding.Value
            : null;

    public bool IsWrittenInput(string name, FlowValue value) => IsWritten(new("this." + name), value);

    private bool IsWritten(ValueReference variable, FlowValue value)
    {
        foreach (var write in writes)
        {
            if (write.Value == variable && write.AppliesTo(value.StaticType))
            {
                return true;
            }
        }
        return false;
    }

    public bool Has(FlowValue? value, string fact)
        => value is not null && _facts.TryGetValue(value.Identity, out var set) && set.Contains(fact);

    public EquatableArray<string> Facts(FlowValue value)
        => _facts.TryGetValue(value.Identity, out var set)
            ? new(set.OrderBy(static s => s, StringComparer.Ordinal))
            : default;

    public void Establish(FlowValue value, EquatableArray<string> facts)
    {
        if (facts.Count == 0)
        {
            return;
        }
        EstablishResultCheck(value, facts);
        if (!_facts.TryGetValue(value.Identity, out var set))
        {
            _facts[value.Identity] = set = [with(StringComparer.Ordinal)];
        }
        foreach (var fact in facts)
        {
            set.Add(fact);
        }
    }

    public void EstablishResultCheck(FlowValue value, EquatableArray<string> facts)
        => _resultChecks?.RemoveWhere(check =>
            check.Fact is { } fact && check.CanBeProvedBy(value) && facts.Contains(fact)
        );

    public void RequireResult(PendingResultCheck check) => (_resultChecks ??= []).Add(check);

    public void ExemptNullResult(FlowValue value)
        => _resultChecks?.RemoveWhere(check => check.Fact is not null && check.Names(value));

    public void ClearResultChecks() => _resultChecks?.Clear();

    public void LinkIterationChecks(FlowValue source, FlowValue item)
    {
        if (_resultChecks is { Count: > 0 } checks)
        {
            _resultChecks = [.. checks.Select(check => check.ForIteration(source, item))];
        }
    }

    public void DropCompletedIterationChecks(FlowValue source, FlowState? successfulIteration)
    {
        if (_resultChecks is not { Count: > 0 } checks)
        {
            return;
        }

        var remaining = successfulIteration?._resultChecks is { Count: > 0 } pending
            ? new HashSet<object>(
                pending.Where(check => check.IsCoveredByIteration(source)).Select(static check => check.Identity))
            : null;
        checks.RemoveWhere(check => check.IsCoveredByIteration(source) && remaining?.Contains(check.Identity) != true);
    }

    public void AliasResultChecks(FlowValue original, FlowValue alias, bool includeChild = true)
    {
        if (_resultChecks is { Count: > 0 } checks && original.Identity != alias.Identity)
        {
            _resultChecks =
            [
                .. checks.Select(check => includeChild || check.Fact is not null ? check.Alias(original, alias) : check)
            ];
        }
    }

    public void IncludeResultChecks(
        FlowState branch,
        LocationInfo? path = null,
        FlowValue? original = null,
        FlowValue? alias = null)
    {
        if (!branch.HasResultChecks)
        {
            return;
        }

        foreach (var check in branch._resultChecks!)
        {
            var pending = original is not null && alias is not null ? check.Alias(original, alias) : check;
            RequireResult(pending.Path is null && path is not null ? pending with { Path = path } : pending);
        }
    }

    public void MarkSkippedWhen(LocationInfo location, FlowState taken)
    {
        if (_resultChecks is not { Count: > 0 } checks)
        {
            return;
        }

        var remaining = taken.ResultCheckIdentities();
        _resultChecks =
        [
            .. checks.Select(check =>
                check.Fact is { } fact
                && check.Path is null
                && remaining?.Contains(check.Identity) != true
                // A null path can also remove a pending check without establishing the fact.
                && check.Aliases.Any(value => taken.Has(value, fact) && !Has(value, fact))
                    ? check with { Path = location, SkipsWhen = true }
                    : check
            )
        ];
    }

    public HashSet<object>? ResultCheckIdentities()
        => _resultChecks is { Count: > 0 } checks ? new(checks.Select(static check => check.Identity)) : null;

    public void DropDischargedResultChecks(HashSet<object>? entry, FlowState branch)
    {
        if (entry is not null && _resultChecks is { Count: > 0 } checks)
        {
            var remaining = branch.ResultCheckIdentities();
            checks.RemoveWhere(check => entry.Contains(check.Identity) && remaining?.Contains(check.Identity) != true);
        }
    }

    public void DropEstablishedResultChecks(FlowState? evidence = null)
    {
        evidence ??= this;
        _resultChecks?.RemoveWhere(check =>
            check.Fact is { } fact && check.Aliases.Any(value => evidence.Has(value, fact))
        );
    }

    /// <summary>
    /// This path starts where a computation failed, after the child ran in it.
    /// </summary>
    public void ContinueAfterChild(FlowState failed) => ChildCalls = failed.ChildCalls;

    public FlowState Fork()
    {
        var state = new FlowState(writes)
        {
            _bindings = [with(_bindings)],
            _conditionVariables = _conditionVariables,
            PathStart = PathStart
        };
        state.Adopt(this);
        return state;
    }

    public FlowState EnterBody(EquatableArray<ValueWrite> bodyWrites, LocationInfo call)
    {
        var state = new FlowState(bodyWrites) { PathStart = call };
        state.Adopt(this);
        return state;
    }

    public void Adopt(FlowState branch)
    {
        _facts.Clear();
        foreach (var pair in branch._facts)
        {
            _facts[pair.Key] = new(pair.Value, StringComparer.Ordinal);
        }
        _resultChecks = branch.HasResultChecks ? [.. branch._resultChecks!] : null;
        ChildCalls = branch.ChildCalls;
        _paths = branch._paths;
        _joinedValue = branch._joinedValue;
    }

    public void Intersect(FlowState branch)
    {
        foreach (var pair in _facts)
        {
            if (branch._facts.TryGetValue(pair.Key, out var other))
            {
                pair.Value.IntersectWith(other);
            }
            else
            {
                pair.Value.Clear();
            }
        }
        if (ChildCalls != branch.ChildCalls)
        {
            ChildCalls = (ChildCalls, branch.ChildCalls)
                is
                    (ChildCallCount.Unknown, ChildCallCount.Once)
                    or
                    (ChildCallCount.Once, ChildCallCount.Unknown)
                ? ChildCallCount.Unknown
                : ChildCallCount.Invalid;
        }
    }

    public void IncludeIndependentBranch(FlowState branch, ChildCallCount entry)
    {
        foreach (var pair in branch._facts)
        {
            if (_facts.TryGetValue(pair.Key, out var facts))
            {
                facts.UnionWith(pair.Value);
            }
            else
            {
                _facts.Add(pair.Key, new(pair.Value, StringComparer.Ordinal));
            }
        }
        if (branch.ChildCalls == ChildCallCount.Invalid)
        {
            InvalidateChildCalls();
        }
        else if (branch.ChildCalls != entry)
        {
            if (branch.ChildCalls == ChildCallCount.Once)
            {
                VisitChild();
            }
            else
            {
                VisitUnknownChild();
            }
        }
    }

    private sealed record Binding(FlowValue Value, bool IsWritten);
}
