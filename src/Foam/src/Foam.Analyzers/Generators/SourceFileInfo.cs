using System.Collections.Immutable;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Groups a batch's finished step declarations by namespace before they are printed.
/// </summary>
internal sealed record SourceFileInfo(ImmutableArray<string> Aliases, ImmutableArray<NamespaceFileInfo> Namespaces)
{
    private static SortedSet<string>? CollectAliases(PlanOperationInfo node, SortedSet<string>? aliases)
    {
        if (node.Call?.ExternAlias is { } alias)
        {
            (aliases ??= [with(StringComparer.Ordinal)]).Add(CSharpIdentifier.Escape(alias));
        }
        foreach (var child in node.FlowChildren)
        {
            aliases = CollectAliases(child, aliases);
        }
        return aliases;
    }

    public static SourceFileInfo Create(
        EquatableArray<RecordGenerationInfo> records,
        CancellationToken cancellationToken)
    {
        SortedSet<string>? aliases = null;
        foreach (var record in records)
        {
            if (record.Shape.ExternAliases.Count != 0)
            {
                (aliases ??= [with(StringComparer.Ordinal)]).UnionWith(record.Shape.ExternAliases);
            }
            if (record.Plan is { } plan)
            {
                aliases = CollectAliases(plan, aliases);
            }
        }
        var namespaces = ImmutableArray.CreateBuilder<NamespaceFileInfo>();
        foreach (var group in records.GroupBy(static record => (record.Shape.Group, record.Contract.Namespace)))
        {
            var steps = ImmutableArray.CreateBuilder<StepFileInfo>();
            var extensions = ImmutableArray.CreateBuilder<StepFileInfo>();
            foreach (var record in group)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var step = new StepFileInfo(record);
                steps.Add(step);
                if (step.Group is not null && !step.OmitFactory && !step.ExtensionParameters.IsDefault)
                {
                    extensions.Add(step);
                }
            }
            namespaces.Add(
                new(
                    group.Key.Group?.Namespace ?? group.Key.Namespace,
                    steps.ToImmutable(),
                    extensions.ToImmutable(),
                    group.Key.Group));
        }
        return new(aliases is null ? [] : [.. aliases], namespaces.ToImmutable());
    }
}
