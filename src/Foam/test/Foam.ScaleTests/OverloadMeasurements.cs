using System.Diagnostics;
using System.Globalization;
using System.Text;
using Foam.Workloads;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.ScaleTests;

/// <summary>
/// One edit in a project with two steps for each call name, or with the same steps under distinct names.
/// </summary>
internal static class OverloadMeasurements
{
    private const int Repetitions = 9;
    private const int GroupSize = 20;

    private static readonly CSharpParseOptions s_parser = new(LanguageVersion.CSharp15);

    public static void Run(int count, int overloaded)
    {
        var leaves = count / 5;
        var compositions = count - 2 * leaves;
        ArgumentOutOfRangeException.ThrowIfGreaterThan(overloaded, leaves);

        var files = new Dictionary<string, Func<int, string>>(StringComparer.Ordinal);
        for (var first = 0; first < leaves; first += GroupSize)
        {
            var start = first;
            files[$"A{first}"] = version => DeclareLeaves("A", "Get", "int", start, version);
            files[$"B{first}"] = version => DeclareLeaves("B", "", "string", start, version, overloaded);
        }
        for (var first = 0; first < compositions; first += GroupSize)
        {
            var start = first;
            files[$"C{first}"] = version => DeclareCompositions(start, leaves, overloaded, version);
        }
        files["Extra"] = static version =>
            "using Foam;\nnamespace D;\n"
            + $"[Step] public partial record Extra{version}(int X) {{ private Result<int> Execute() => Flow.Ok(X); }}";
        files["Other"] = static version => $"static class Other {{ public static int Value => {version}; }}";

        // The first composition file calls the overloaded names, the last one does not.
        var last = "C" + (compositions - GroupSize).ToString(CultureInfo.InvariantCulture);
        foreach (
            var (label, file) in new[]
            {
                ("Unrelated file", "Other"),
                ("New step", "Extra"),
                ("Leaf body", "A0"),
                ("Composition without overload", last),
                ("Composition with overload", "C0")
            })
        {
            var compilation = Create(files);
            var driver = CompilerWorkload.CreateDriver().RunGenerators(compilation);
            CompilerWorkload.Check(driver.GetRunResult().Diagnostics);
            var samples = new List<(double Milliseconds, long Bytes)>();
            for (var version = 1; version <= Repetitions + 2; version++)
            {
                var old = compilation.SyntaxTrees.Single(tree => tree.FilePath == file + ".cs");
                compilation = compilation.ReplaceSyntaxTree(old, Parse(file, files[file](version)));
                samples.Add(Measure(ref driver, compilation));
            }
            CompilerWorkload.Check(driver.GetRunResult().Diagnostics);
            // The first edits compile the generator's code.
            Write(label, samples.Skip(2));
        }

        var cold = new List<(double, long)>();
        for (var i = 0; i < 5; i++)
        {
            var driver = CompilerWorkload.CreateDriver();
            cold.Add(Measure(ref driver, Create(files)));
        }
        Write("Cold", cold);

        void Write(string label, IEnumerable<(double Milliseconds, long Bytes)> samples)
        {
            var bytes = samples.Select(static sample => sample.Bytes / 1048576d).Order().ToArray();
            var times = samples.Select(static sample => sample.Milliseconds).Order().ToArray();
            Console.WriteLine(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{count} steps\t{overloaded} overloaded\t{label}\t"
                        + $"{bytes[bytes.Length / 2]:F2} MiB ({bytes[0]:F2} to {bytes[^1]:F2})\t"
                        + $"{times[times.Length / 2]:F1} ms ({times[0]:F1} to {times[^1]:F1})"));
        }
    }

    private static (double Milliseconds, long Bytes) Measure(ref GeneratorDriver driver, Compilation compilation)
    {
        var bytes = GC.GetTotalAllocatedBytes(precise: true);
        var start = Stopwatch.GetTimestamp();
        driver = driver.RunGenerators(compilation);
        var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        return (elapsed, GC.GetTotalAllocatedBytes(precise: true) - bytes);
    }

    private static string DeclareLeaves(
        string ns,
        string name,
        string input,
        int first,
        int version,
        int overloaded = 0)
    {
        var text = new StringBuilder($"using Foam;\nnamespace {ns};\npublic static partial class Leaves\n{{\n");
        for (var i = first; i < first + GroupSize; i++)
        {
            var record =
                name.Length != 0 ? name
                : i < overloaded ? "Get" : "Say";
            text.AppendLine(
                CultureInfo.InvariantCulture,
                $"    [Step] public partial record {record}{i}({input} X) "
                    + $"{{ private Result<{input}> Execute() {{ var y = {version}; return Flow.Ok(X); }} }}");
        }
        return text.AppendLine("}").ToString();
    }

    private static string DeclareCompositions(int first, int leaves, int overloaded, int version)
    {
        var text = new StringBuilder(
            "using Foam;\nusing static A.LeavesExtensions;\nusing static B.LeavesExtensions;\nnamespace C;\n");
        for (var i = first; i < first + GroupSize; i++)
        {
            var leaf = i % leaves;
            var second = leaf < overloaded ? "Get" : "Say";
            text.AppendLine(
                CultureInfo.InvariantCulture,
                $"[Step] public partial record Run{i}(int Id, string Text) {{ private IStep<string> Execute() => "
                    + $"from a in Get{leaf}(Id + {version}) from b in {second}{leaf}(Text) select b + a; }}");
        }
        return text.ToString();
    }

    private static SyntaxTree Parse(string file, string text)
        => CSharpSyntaxTree.ParseText(text, s_parser, file + ".cs");

    private static CSharpCompilation Create(Dictionary<string, Func<int, string>> files)
    {
        var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var references = new[] { typeof(object), typeof(IStep<>), typeof(Console), typeof(IServiceProvider) }
            .Select(type => type.Assembly.Location)
            .Concat(
                new[]
                {
                    "System.Runtime",
                    "System.Collections",
                    "System.Collections.Immutable",
                    "System.Linq",
                    "System.Threading",
                    "System.Threading.Tasks"
                }.Select(name => Path.Combine(runtime, name + ".dll")))
            .Distinct()
            .Select(path => MetadataReference.CreateFromFile(path));
        return CSharpCompilation.Create(
            "Consumer",
            files.Select(static pair => Parse(pair.Key, pair.Value(0))),
            references,
            new(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable,
                deterministic: true));
    }
}
