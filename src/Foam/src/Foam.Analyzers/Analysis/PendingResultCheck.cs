using System.Collections.Immutable;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// A check still due on at least one path. On that path, every listed value names the same result.
/// </summary>
internal sealed record PendingResultCheck(
    string? Fact,
    ImmutableArray<FlowValue> Aliases,
    LocationInfo Site,
    string Call,
    string Step,
    LocationInfo? PrivateCall,
    LocationInfo? Path = null)
{
    // All path copies of a check have the same identity, even if they gain different aliases.
    public object Identity { get; } = new();

    // This belongs to the lookup contract, not to any later view of its result.
    public int CollectionIterationDepth { get; init; }

    public bool SkipsWhen { get; init; }

    // These values can prove the check inside an iteration, but do not name the loaded value.
    private ImmutableArray<(FlowValue Value, int Depth)> IterationAliases { get; init; } = [];

    // A wrapper uses a check with no fact to track where it returns its successful child.
    public bool Names(FlowValue value) => Aliases.Contains(value.Identity);

    public bool CanBeProvedBy(FlowValue value)
        => Names(value)
        || IterationAliases.Any(alias => alias.Value == value.Identity)
        || value.ResultElement is { } element && NamesResult(element);

    public bool IsCoveredByIteration(FlowValue source)
        => source.ResultElement is { } element && NamesResult(element) || IterationDepth(source) > 0;

    public PendingResultCheck ForIteration(FlowValue source, FlowValue item)
    {
        var depth = IterationDepth(source);
        return depth > 0 ? this with { IterationAliases = IterationAliases.Add((item.Identity, depth - 1)) } : this;
    }

    private int IterationDepth(FlowValue source)
    {
        int? depth = Names(source) ? CollectionIterationDepth : null;
        foreach (var (value, elementDepth) in IterationAliases)
        {
            if (value == source.Identity)
            {
                depth = Math.Min(depth ?? elementDepth, elementDepth);
            }
        }
        return depth.GetValueOrDefault();
    }

    public bool NamesResult(FlowValue value)
        => Names(value)
        || value.ResultElement is { } element && NamesResult(element)
        || value.ResultTupleItems?.Any(NamesResult) == true;

    public PendingResultCheck Alias(FlowValue original, FlowValue alias)
    {
        if (original.Identity == alias.Identity)
        {
            return this;
        }
        var check = Names(original) && !Names(alias) ? this with { Aliases = Aliases.Add(alias.Identity) } : this;
        foreach (var (value, depth) in IterationAliases)
        {
            var replacement = (alias.Identity, depth);
            if (value == original.Identity && !check.IterationAliases.Contains(replacement))
            {
                check = check with { IterationAliases = check.IterationAliases.Add(replacement) };
            }
        }
        if (original.ResultElement is { } element && NamesResult(element))
        {
            alias.ResultElement ??= new FlowValue(element.Type);
            check = check.Alias(element, alias.ResultElement);
        }
        if (original.ResultTupleItems is { } items && items.Any(NamesResult))
        {
            alias.ResultTupleItems ??= items
                .Select(static item => new FlowValue(item.Type, valueType: item.ResultCheckType))
                .ToArray();
            var targets = alias.ResultTupleItems;
            if (targets.Length == items.Length)
            {
                for (var i = 0; i < items.Length; i++)
                {
                    check = check.Alias(items[i], targets[i]);
                }
            }
        }
        return check;
    }
}
