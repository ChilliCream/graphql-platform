using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Foam.Workloads;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.ScaleTests;

internal enum CacheComparisonMode { Measure, Verify, Track }

/// <summary>
/// Measures independent edits from the same warm driver and checks generated output against clean runs.
/// </summary>
internal static class CacheComparison
{
    public static void Run(int count, CacheComparisonMode mode, bool computed, NullableComputedShape nullableShapes)
    {
        var input = CompilerWorkload.Create(count, compareCallers: true);
        if (computed)
        {
            input = ComputedValues.Apply(input, count, nullableShapes);
        }
        var edits = new[] { EditKind.PrivateContract, EditKind.LeafBody, EditKind.CompositionBody, EditKind.AddStep };
        var (baseline, _) = RunEdit("Cold", CompilerWorkload.CreateDriver(track: mode == CacheComparisonMode.Track), input, mode, nullableShapes);
        if (mode == CacheComparisonMode.Measure)
        {
            foreach (var edit in edits)
            {
                _ = baseline.RunGeneratorsAndUpdateCompilation(CompilerWorkload.Edit(input, edit), out _, out var diagnostics);
                CompilerWorkload.Check(diagnostics);
            }
        }

        foreach (var edit in edits)
        {
            var changed = CompilerWorkload.Edit(input, edit);
            var (_, result) = RunEdit(edit.ToString(), baseline, changed, mode, nullableShapes);
            if (mode != CacheComparisonMode.Measure)
            {
                var fresh = CompilerWorkload.CreateDriver().RunGenerators(changed).GetRunResult();
                CompilerWorkload.Check(fresh.Diagnostics);
                if (!Files(result).SequenceEqual(Files(fresh))
                    || !result.Diagnostics.Select(d => d.ToString()).SequenceEqual(fresh.Diagnostics.Select(d => d.ToString())))
                {
                    throw new InvalidOperationException($"{edit} differs from a clean generator run.");
                }
            }
        }
    }

    private static (GeneratorDriver Driver, GeneratorDriverRunResult Result) RunEdit(
        string label, GeneratorDriver driver, CSharpCompilation input, CacheComparisonMode mode,
        NullableComputedShape nullableShapes)
    {
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        var start = Stopwatch.GetTimestamp();
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
        var elapsed = Stopwatch.GetElapsedTime(start);
        var bytes = GC.GetTotalAllocatedBytes(precise: true) - allocated;
        CompilerWorkload.Check(diagnostics);
        var result = driver.GetRunResult();
        Console.WriteLine(FormattableString.Invariant($"{label}\t{elapsed.TotalMilliseconds:F2}\t{bytes / 1048576d:F2}"));
        if (mode != CacheComparisonMode.Measure)
        {
            var compilerDiagnostics = output.GetDiagnostics();
            if (nullableShapes != NullableComputedShape.None)
            {
                ComputedValues.ExplainMissingNullableInference(compilerDiagnostics);
            }
            CompilerWorkload.Check(compilerDiagnostics);
            foreach (var diagnostic in result.Diagnostics)
            {
                Console.WriteLine($"Diagnostic\t{diagnostic}");
            }
            foreach (var (hint, hash) in Files(result))
            {
                Console.WriteLine($"Source\t{hint}\t{hash}");
            }
            foreach (var stage in result.Results.Single().TrackedSteps.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                var counts = stage.Value.SelectMany(step => step.Outputs).GroupBy(entry => entry.Reason)
                    .OrderBy(group => group.Key).Select(group => $"{group.Key}={group.Count()}");
                Console.WriteLine($"Stage\t{stage.Key}\t{string.Join(" ", counts)}");
            }
        }
        return (driver, result);
    }

    private static IEnumerable<(string Hint, string Hash)> Files(GeneratorDriverRunResult result)
        => result.Results.Single().GeneratedSources.OrderBy(file => file.HintName, StringComparer.Ordinal)
            .Select(file => (file.HintName, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(file.SourceText.ToString())))));
}
