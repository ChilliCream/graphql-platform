using System.Diagnostics;
using Foam.Workloads;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.ScaleTests;

/// <summary>
/// Follows one live driver through repeated body edits in different files.
/// </summary>
internal static class EditHistoryMeasurements
{
    public static void Run(int count)
    {
        const int edits = 2_000;
        var compilation = CompilerWorkload.Create(count);
        var driver = CompilerWorkload.CreateDriver().RunGenerators(compilation);
        CompilerWorkload.Check(driver.GetRunResult().Diagnostics);
        var previous = new WeakReference<Compilation>[edits];
        var times = new double[edits];
        var files = compilation.SyntaxTrees.Length - 1;

        ReportHeap(0);
        for (var i = 0; i < edits; i++)
        {
            previous[i] = new(compilation);
            var next = Edit(compilation, i % files, i + 1);
            var timestamp = Stopwatch.GetTimestamp();
            driver = driver.RunGenerators(next);
            times[i] = Stopwatch.GetElapsedTime(timestamp).TotalMilliseconds;
            CompilerWorkload.Check(driver.GetRunResult().Diagnostics);
            compilation = next;
            if ((i + 1) % 1_000 == 0)
            {
                ReportHeap(i + 1);
            }
        }

        var retained = previous.Count(static reference => reference.TryGetTarget(out _));
        Console.WriteLine($"{edits} edits in {Math.Min(files, edits)} files. Earlier compilations alive = {retained}.");
        Console.WriteLine($"First 100 edits median {times[..100].Order().ElementAt(50):N1} ms, "
            + $"last 100 median {times[^100..].Order().ElementAt(50):N1} ms.");

        var fresh = CompilerWorkload.CreateDriver().RunGenerators(compilation).GetRunResult();
        CompilerWorkload.Check(fresh.Diagnostics);
        var edited = driver.GetRunResult().Results.Single().GeneratedSources;
        var expected = fresh.Results.Single().GeneratedSources;
        if (edited.Length != expected.Length || !edited.Zip(expected).All(static pair =>
            pair.First.HintName == pair.Second.HintName && pair.First.SourceText.ContentEquals(pair.Second.SourceText)))
        {
            throw new InvalidOperationException("Repeated edits diverged from a clean generation.");
        }
        Console.WriteLine($"All {edited.Length} files match a clean run.");
    }

    private static void ReportHeap(int edits)
    {
        var bytes = GC.GetTotalMemory(forceFullCollection: true);
        Console.WriteLine($"Managed heap after {edits} edits and full GC = {bytes / 1048576d:N1} MiB.");
    }

    private static CSharpCompilation Edit(CSharpCompilation compilation, int file, int value)
    {
        var tree = compilation.SyntaxTrees[file];
        var source = tree.GetText().ToString();
        const string condition = "Id == ";
        var index = source.IndexOf(condition, StringComparison.Ordinal);
        if (index < 0)
        {
            throw new InvalidOperationException($"Missing leaf condition in {tree.FilePath}.");
        }
        var start = index + condition.Length;
        var end = source.IndexOf(" ?", start, StringComparison.Ordinal);
        var edited = source[..start] + value + source[end..];
        var replacement = CSharpSyntaxTree.ParseText(edited, (CSharpParseOptions)tree.Options, tree.FilePath);
        return compilation.ReplaceSyntaxTree(tree, replacement);
    }
}
