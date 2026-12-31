using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Foam.Workloads;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Foam.ScaleTests;

internal static class InferredCallMeasurements
{
    private static readonly (string Name, string Body)[] s_shapes =
    [
        ("MapThen", "Leaves.A(id).Map(x => x + 1).Then(y => Leaves.A(y))"),
        ("InferredGeneric", "Leaves.A(id).Then(x => Leaves.Echo((int)x)).Map(y => y + 1)"),
        ("OkInThen", "Leaves.A(id).Then(x => Flow.Ok(x + 1)).Map(y => y + 2)"),
        ("UnresolvedGeneric", "Leaves.A(id).Then(x => Leaves.Echo(x)).Map(y => y + 1)")
    ];

    public static void Run(int count, bool track, bool verify)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

        var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var references = new[] { typeof(object), typeof(System.Collections.Immutable.ImmutableArray), typeof(IStep<>), typeof(Console), typeof(IServiceProvider) }
            .Select(type => type.Assembly.Location)
            .Concat(new[] { "System.Runtime", "System.Collections", "System.Linq", "System.Threading", "System.Threading.Tasks" }
                .Select(name => Path.Combine(runtime, name + ".dll")))
            .Distinct()
            .Select(path => MetadataReference.CreateFromFile(path));
        var template = CSharpCompilation.Create("Consumer", references: references,
            options: new(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable, deterministic: true));
        var parser = new CSharpParseOptions(LanguageVersion.CSharp15);
        var leaves = CSharpSyntaxTree.ParseText("""
            using Foam;
            public static partial class Leaves
            {
                [Step] public partial record A(int X) { private int Execute() => X; }
                [Step] public partial record Echo<T>(T Value) { private T Execute() => Value; }
            }
            """, parser, "Steps.cs");
        foreach (var (name, body) in s_shapes)
        {
            var input = template.AddSyntaxTrees(leaves).AddSyntaxTrees(CreateFiles(count, body, parser));
            var edited = EditFirstComposition(input);

            // Warm the generator code paths without repeating the unmeasured large workload.
            var warmInput = count <= 600 ? input : template.AddSyntaxTrees(leaves).AddSyntaxTrees(CreateFiles(600, body, parser));
            var warm = CompilerWorkload.CreateDriver().RunGenerators(warmInput);
            _ = warm.RunGenerators(EditFirstComposition(warmInput));

            var driver = Measure(name, "Cold", CompilerWorkload.CreateDriver(track: track), input);
            var updated = Measure(name, "CompositionBody", driver, edited);
            if (verify)
            {
                Verify(name, "Cold", driver, input);
                Verify(name, "CompositionBody", updated, edited);
            }
            if (track)
            {
                foreach (var (stage, steps) in updated.GetRunResult().Results.Single().TrackedSteps.OrderBy(pair => pair.Key))
                {
                    var counts = steps.SelectMany(step => step.Outputs).GroupBy(output => output.Reason)
                        .OrderBy(group => group.Key).Select(group => $"{group.Key}={group.Count()}");
                    var milliseconds = TimeSpan.FromTicks(steps.Sum(step => step.ElapsedTime.Ticks)).TotalMilliseconds;
                    Console.WriteLine(FormattableString.Invariant($"Stage\t{name}\t{stage}\t{string.Join(' ', counts)}\t{milliseconds:F2} ms"));
                }
            }
        }
    }

    private static GeneratorDriver Measure(string shape, string phase, GeneratorDriver driver, CSharpCompilation input)
    {
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        driver = driver.RunGenerators(input);
        var elapsed = Stopwatch.GetElapsedTime(start);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
        var diagnostics = driver.GetRunResult().Diagnostics.GroupBy(issue => (issue.Id, issue.Severity))
            .OrderBy(group => group.Key.Id, StringComparer.Ordinal)
            .Select(group => $"{group.Key.Id}/{group.Key.Severity}={group.Count()}");
        Console.WriteLine(FormattableString.Invariant($"{shape}\t{phase}\t{elapsed.TotalMilliseconds:F2}\t{allocated}\t{string.Join(' ', diagnostics)}"));
        return driver;
    }

    private static void Verify(string shape, string phase, GeneratorDriver driver, CSharpCompilation input)
    {
        _ = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
        var compilerDiagnostics = output.GetDiagnostics();
        if (diagnostics.IsEmpty)
        {
            CompilerWorkload.Check(compilerDiagnostics);
        }

        var result = driver.GetRunResult();
        var fresh = CompilerWorkload.CreateDriver().RunGenerators(input).GetRunResult();
        if (!Files(result).SequenceEqual(Files(fresh))
            || !result.Diagnostics.Select(diagnostic => diagnostic.ToString())
                .SequenceEqual(fresh.Diagnostics.Select(diagnostic => diagnostic.ToString())))
        {
            throw new InvalidOperationException($"{shape} {phase} differs from a clean generator run.");
        }
        foreach (var (hint, hash) in Files(result))
        {
            Console.WriteLine($"Source\t{shape}\t{phase}\t{hint}\t{hash}");
        }
        foreach (var diagnostic in diagnostics.Concat(compilerDiagnostics))
        {
            Console.WriteLine($"Diagnostic\t{shape}\t{phase}\t{diagnostic.Severity}\t{diagnostic}");
        }

        static IEnumerable<(string Hint, string Hash)> Files(GeneratorDriverRunResult run)
            => run.Results.Single().GeneratedSources.OrderBy(file => file.HintName, StringComparer.Ordinal)
                .Select(file => (file.HintName, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(file.SourceText.ToString())))));
    }

    private static CSharpCompilation EditFirstComposition(CSharpCompilation input)
    {
        var tree = input.SyntaxTrees[1];
        var text = tree.GetText();
        var start = text.ToString().IndexOf("Leaves.A(0)", StringComparison.Ordinal) + "Leaves.A(".Length;
        return input.ReplaceSyntaxTree(tree, tree.WithChangedText(text.WithChanges(new TextChange(new(start, 1), "1000"))));
    }

    private static IEnumerable<SyntaxTree> CreateFiles(int count, string body, CSharpParseOptions parser)
    {
        const int groupSize = 50;
        for (var first = 0; first < count; first += groupSize)
        {
            var text = new StringBuilder("using Foam;\n");
            for (var id = first; id < Math.Min(first + groupSize, count); id++)
            {
                var expression = body.Replace("id", id.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
                text.AppendLine(CultureInfo.InvariantCulture,
                    $"[Step] public partial record C{id} {{ private IStep<int> Execute() => {expression}; }}");
            }
            yield return CSharpSyntaxTree.ParseText(text.ToString(), parser, $"File{first / groupSize}.cs");
        }
    }
}
