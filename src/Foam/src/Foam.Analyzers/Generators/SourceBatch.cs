using System.Collections.Immutable;
using System.Globalization;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Keeps the generated parts of an authored file together for Roslyn's document diagnostics.
/// </summary>
internal sealed record SourceBatch(string Hint, EquatableArray<RecordGenerationInfo> Items)
{
    private const int IndividualFileLimit = 128;
    private const int RecordsPerGroup = 64;
    private const int MaxFiles = 1024;

    public static ImmutableArray<SourceBatch> Partition(
        string prefix,
        ImmutableArray<RecordOutput> records,
        CancellationToken cancellationToken)
    {
        var result = ImmutableArray.CreateBuilder<SourceBatch>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var overloaded = FindOverloadedNames(records, cancellationToken);
        if (records.Length <= IndividualFileLimit)
        {
            foreach (var item in records)
            {
                var hint = HintFor(item.Stage, GetHintKey(item.Record.Contract, overloaded), names);
                result.Add(new(hint, new([item.Record])));
            }
            return result.ToImmutable();
        }

        var groups = GroupBySourceFile(records, cancellationToken);
        if (groups.Count <= MaxFiles)
        {
            foreach (var group in groups)
            {
                var hint = HintFor(prefix, GetHintKey(group[0].Contract, overloaded), names);
                result.Add(new(hint, new(group)));
            }
        }
        else
        {
            // Many one-record files would create thousands of partial Steps
            // declarations. Keep each group intact while bounding that count.
            var partitions = new List<RecordGenerationInfo>?[MaxFiles];
            foreach (var group in groups)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var index = Hash(GetHintKey(group[0].Contract, overloaded)) % MaxFiles;
                (partitions[index] ??= []).AddRange(group);
            }
            for (var i = 0; i < partitions.Length; i++)
            {
                if (partitions[i] is { } items)
                {
                    result.Add(new(prefix + "." + i + ".g.cs", new(items)));
                }
            }
        }
        return result.ToImmutable();
    }

    private static HashSet<(string Namespace, string Name)>? FindOverloadedNames(
        ImmutableArray<RecordOutput> records,
        CancellationToken cancellationToken)
    {
        HashSet<(string Namespace, string Name)>? genericNames = null;
        HashSet<(string Namespace, string Name)>? overloaded = null;
        foreach (var item in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var contract = item.Record.Contract;
            if (contract.Arity != 0
                && !(genericNames ??= []).Add((contract.Namespace, contract.Name)))
            {
                (overloaded ??= []).Add((contract.Namespace, contract.Name));
            }
        }
        if (genericNames is not null)
        {
            foreach (var item in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var contract = item.Record.Contract;
                if (contract.Arity == 0
                    && genericNames.Contains((contract.Namespace, contract.Name)))
                {
                    (overloaded ??= []).Add((contract.Namespace, contract.Name));
                }
            }
        }
        return overloaded;
    }

    private static List<List<RecordGenerationInfo>> GroupBySourceFile(
        ImmutableArray<RecordOutput> records,
        CancellationToken cancellationToken)
    {
        // Use the path only for grouping. Hints and partition keys must be
        // independent of absolute checkout paths. Split unusually large inputs.
        var current = new Dictionary<string, List<RecordGenerationInfo>>(StringComparer.Ordinal);
        var groups = new List<List<RecordGenerationInfo>>();
        foreach (var item in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = item.Record.Shape.SourceFile;
            if (!current.TryGetValue(file, out var group) || group.Count == RecordsPerGroup)
            {
                current[file] = group = [];
                groups.Add(group);
            }
            group.Add(item.Record);
        }

        return groups;
    }

    private static string GetHintKey(StepContract contract, HashSet<(string Namespace, string Name)>? overloaded)
        => contract.Arity > 0 && overloaded?.Contains((contract.Namespace, contract.Name)) is true
            ? contract.DisplayName + ".arity" + contract.Arity.ToString(CultureInfo.InvariantCulture)
            : contract.DisplayName;

    private static string HintFor(string stage, string key, HashSet<string> used)
    {
        var prefix = stage + "." + key.Replace("@", "");
        var name = prefix;
        for (var i = 1; !used.Add(name); i++)
        {
            name = prefix + "." + i;
        }
        return name + ".g.cs";
    }

    private static uint Hash(string name)
    {
        var hash = 2166136261u;
        foreach (var character in name)
        {
            hash = unchecked((hash ^ character) * 16777619);
        }
        return hash;
    }
}
