using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using Foam.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.Workloads;

internal enum EditKind
{
    Unrelated,
    Signature,
    LeafBody,
    LeafContract,
    PrivateContract,
    SharedContract,
    CompositionBody,
    AddStep
}

/// <summary>
/// Deterministic sources and independent edits shared by both compiler performance runners.
/// </summary>
internal static partial class CompilerWorkload
{
    private static readonly CSharpParseOptions s_parser = new(LanguageVersion.CSharp15);

    public static CSharpCompilation Create(
        int count,
        int groupSize = 20,
        bool singleNamespace = false,
        bool deep = false,
        bool compareCallers = false,
        bool reusableCaller = false)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 10);
        ArgumentOutOfRangeException.ThrowIfLessThan(groupSize, 1);
        var trees = Enumerable.Range(0, (count + groupSize - 1) / groupSize)
            .Select(i => CSharpSyntaxTree.ParseText(
                Group(i, count, groupSize, singleNamespace, deep, compareCallers, reusableCaller), s_parser, $"Group{i}.cs"))
            .ToList();
        trees.Add(CSharpSyntaxTree.ParseText("class Unrelated { int A => 1; }", s_parser, "Unused.cs"));

        return CSharpCompilation.Create(
            "Scale",
            trees,
            new[] { typeof(object), typeof(ImmutableArray), typeof(IStep<>), typeof(System.Runtime.GCSettings) }
                .Select(t => t.Assembly.Location)
                .Append(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "System.Runtime.dll"))
                .Distinct()
                .Select(path => MetadataReference.CreateFromFile(path)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));
    }

    /// <summary>
    /// Adds what the startup check reads, so that the generator writes a step list with entries: the container
    /// reference, a service on most <c>Result</c> leaves, and compositions that call a closed generic leaf.
    /// </summary>
    public static CSharpCompilation AddStepListEntries(CSharpCompilation compilation, int planCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(planCount, 1);

        foreach (var tree in compilation.SyntaxTrees.ToArray())
        {
            var text = tree.GetText().ToString();
            var changed = ResultLeaf().Replace(text, "private Result<int> Execute(global::Registrations.Clock clock)");
            if (changed != text)
            {
                compilation = compilation.ReplaceSyntaxTree(
                    tree,
                    CSharpSyntaxTree.ParseText(changed, s_parser, tree.FilePath));
            }
        }

        var plans = new StringBuilder(
            """
            using Foam;
            using static Registrations.Steps;
            namespace Registrations;
            public sealed class Clock;
            [Step] public sealed partial record Fetch<T> { private int Execute(Clock clock) => 1; }

            """);
        for (var i = 0; i < planCount; i++)
        {
            plans.AppendLine(
                $"[Step] public sealed partial record Pick{i} {{ private IStep<int> Execute() => Fetch<int>(); }}");
        }

        return compilation
            .AddReferences(MetadataReference.CreateFromFile(typeof(IServiceCollection).Assembly.Location))
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(plans.ToString(), s_parser, "Registrations.cs"));
    }

    public static GeneratorDriver CreateDriver(IIncrementalGenerator? generator = null, bool track = false)
        => CSharpGeneratorDriver.Create(
            [(generator ?? new FoamGenerator()).AsSourceGenerator()],
            parseOptions: s_parser,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, track));

    public static CSharpCompilation Edit(CSharpCompilation compilation, EditKind edit)
    {
        if (edit == EditKind.AddStep)
        {
            return compilation.AddSyntaxTrees(
                CSharpSyntaxTree.ParseText(
                    """
                    using Foam;
                    namespace Area0;

                    [Step]
                    public sealed partial record Added(int Id)
                    {
                        private Result<int> Execute() => Flow.Ok(Id);
                    }
                    """,
                    s_parser,
                    "Added.cs"));
        }

        var (path, before, after) = edit switch
        {
            EditKind.Unrelated => ("Unused.cs", "1", "2"),
            EditKind.Signature => ("Unused.cs", "int A", "long A"),
            EditKind.LeafBody => ("Group0.cs", "Id == 0", "Id == 1"),
            EditKind.CompositionBody => ("Group0.cs", "Execute() => Load8(Id)", "Execute() => Load8(Id + 1)"),
            EditKind.LeafContract => ("Group0.cs", "Error(new Missing0())", "Error(new Gone0())"),
            EditKind.PrivateContract => ("Group0.cs", "Error(new Missing0())", "Error(new Changed0())"),
            EditKind.SharedContract => ("Group0.cs", "Error(new Missing1())", "Error(new Changed1())"),
            _ => throw new ArgumentOutOfRangeException(nameof(edit))
        };
        var tree = compilation.SyntaxTrees.First(t => t.FilePath == path);
        var text = tree.GetText();
        var start = text.ToString().IndexOf(before, StringComparison.Ordinal);
        if (start < 0 && edit == EditKind.SharedContract)
        {
            // With one declaration per file Load1 lives in the second file.
            tree = compilation.SyntaxTrees.First(t => t.FilePath == "Group1.cs");
            text = tree.GetText();
            start = text.ToString().IndexOf(before, StringComparison.Ordinal);
        }
        if (start < 0)
        {
            throw new InvalidOperationException($"Cannot apply {edit} to {tree.FilePath}.");
        }
        var change = new TextChange(new TextSpan(start, before.Length), after);
        return compilation.ReplaceSyntaxTree(tree, tree.WithChangedText(text.WithChanges(change)));
    }

    public static void Check(ImmutableArray<Diagnostic> diagnostics)
    {
        if (diagnostics.IsEmpty)
        {
            return;
        }
        var errors = diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning).Take(5).ToArray();
        if (errors.Length != 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, errors.Select(d => d.ToString())));
        }
    }

    private static string Group(
        int group, int count, int groupSize, bool single, bool deep, bool compareCallers, bool reusableCaller)
    {
        var ns = single || deep ? "AllSteps" : "Area" + group * groupSize / 500;
        var b = new StringBuilder();
        b.AppendLine($"using Foam; using static Foam.Flow; using static {ns}.Steps; namespace {ns};");
        for (var i = group * groupSize; i < Math.Min((group + 1) * groupSize, count); i++)
        {
            if (i == 0)
            {
                b.AppendLine(compareCallers
                    ? "public sealed record Missing0; public sealed record Changed0; public sealed record Changed1;"
                    : "public sealed record Missing0; public sealed record Gone0;");
            }

            if (deep && i > 0)
            {
                b.AppendLine(
                    $"[Step] public readonly partial record struct Load{i}(int Id) {{ private IStep<int> Execute() => Load{i - 1}(Id); }}");
            }
            else if (i % 10 == 9)
            {
                // The private leaf reaches its root either directly or through a composition.
                var tail = compareCallers
                    ? (reusableCaller ? "" : $".Then(x => Load{i - 9}(x))") + ".Then(y => Area0.Steps.Load1(y))"
                    : $".Then(x => Load{i - 2}(x))";
                b.AppendLine(
                    $"[Step] public sealed partial record Read{i}(int Id) {{ private IStep<int> Execute() => Load{i - 1}(Id){tail}; }}");
            }
            else if (i % 10 == 8)
            {
                var source = compareCallers && !reusableCaller ? i - 6 : i - 8;
                b.AppendLine(
                    $"[Step] public readonly partial record struct Load{i}(int Id) {{ private IStep<int> Execute() => Load{source}(Id).Then(x => Load{i - 1}(x)); }}");
            }
            else
            {
                var failure = i % 10 == 0 || compareCallers && i == 1;
                if (failure && i != 0)
                {
                    b.AppendLine($"public sealed record Missing{i};");
                }

                var body = failure ? $"Id == 0 ? Error(new Missing{i}()) : Ok(Id)" : "Ok(Id)";
                b.AppendLine(
                    $"[Step] public readonly partial record struct Load{i}(int Id) {{ private Result<int> Execute() => {body}; }}");
            }
        }
        return b.ToString();
    }

    // Leaves whose number ends in 7 keep no service, so that the list also has leaves to leave out.
    [GeneratedRegex(@"(?<!7\(int Id\) \{ )private Result<int> Execute\(\)")]
    private static partial Regex ResultLeaf();
}
