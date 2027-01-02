using System.Collections.Immutable;
using System.Globalization;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

internal static class PlanHintNames
{
    public static EquatableArray<StepIdentityInfo> Collect(ImmutableArray<RecordOutput> records)
        => new(
            records
                .Where(static item => item.Record.Shape.Kind == ExecutionMethodKind.Composition)
                .Select(static item => item.Record.Contract.Identity)
                .Distinct()
                .OrderBy(static step => step.Namespace, StringComparer.Ordinal)
                .ThenBy(static step => step.Name, StringComparer.Ordinal)
                .ThenBy(static step => step.Arity));

    public static ImmutableDictionary<StepIdentityInfo, int> AssignSuffixes(
        EquatableArray<StepIdentityInfo> steps,
        CancellationToken cancellationToken)
    {
        var suffixes = ImmutableDictionary.CreateBuilder<StepIdentityInfo, int>();
        foreach (
            var group in steps
                .Select(static step => (Step: step, Key: Key(step)))
                .GroupBy(static item => item.Key, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (group.Count() == 1)
            {
                continue;
            }

            var suffix = 1;
            foreach (var item in group.OrderBy(static item => item.Key, StringComparer.Ordinal).Skip(1))
            {
                suffixes.Add(item.Step, suffix++);
            }
        }
        return suffixes.ToImmutable();
    }

    public static string Read(PlanNodeEmissionInfo emission, ImmutableDictionary<StepIdentityInfo, int> suffixes)
    {
        var prefix = emission.Text is null ? "RejectedPlan" : "PlanNodes";
        var key = Key(emission.Step);
        return suffixes.TryGetValue(emission.Step, out var suffix)
            ? $"Foam.{prefix}.{key}.{suffix.ToString(CultureInfo.InvariantCulture)}.g.cs"
            : $"Foam.{prefix}.{key}.g.cs";
    }

    private static string Key(StepIdentityInfo step)
    {
        var arity = (step.PrivateOwnerArity ?? step.Arity).ToString(CultureInfo.InvariantCulture);
        var name = step.DisplayName.Replace("@", "");
        return step.PrivateOwnerArity is not null ? $"{name}.{arity}.PrivateMethod" : $"{name}.{arity}";
    }
}
