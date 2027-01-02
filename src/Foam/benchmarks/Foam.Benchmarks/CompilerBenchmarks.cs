using System.Text;
using BenchmarkDotNet.Attributes;
using Foam.Workloads;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.Benchmarks;

[MemoryDiagnoser]
public class CompilerBenchmarks
{
    private const int RecordCount = 20_000;
    private CSharpCompilation _input = null!;
    private CSharpCompilation _edited = null!;
    private GeneratorDriver _baseline = null!;
    private Compilation _output = null!;

    [Params(0, 1)]
    public int RecursivePercent { get; set; }

    [IterationSetup(Target = nameof(ColdBuildWithForEach))]
    public void PrepareColdBuildWithForEach()
    {
        PrepareColdBuild();
        _input = _input.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(
                """
                using System.Collections.Generic;
                using System.Collections.Immutable;
                using Foam;
                using static Foam.Flow;
                namespace BenchLoops;
                public record Order(List<int> Lines);
                public static partial class Reads
                {
                    [Step] public readonly partial record struct ReadOrder
                    {
                        private Order Execute() => new([1, 2, 3]);
                    }

                    [Step] public readonly partial record struct ReadItem(int Item)
                    {
                        private int Execute() => Item;
                    }
                }

                [Step] public readonly partial record struct ReadItems
                {
                    private IStep<ImmutableArray<int>> Execute()
                        => Reads.ReadOrder().Then(order => ForEach(order.Lines, item => Reads.ReadItem(item)));
                }
                """,
                (CSharpParseOptions)_input.SyntaxTrees.First().Options,
                "ForEach.cs"));
    }

    [IterationSetup(Target = nameof(ColdBuildWithParallelForEach))]
    public void PrepareColdBuildWithParallelForEach()
    {
        PrepareColdBuild();
        _input = _input.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(
                """
                using System.Collections.Generic;
                using System.Collections.Immutable;
                using Foam;
                using static Foam.Flow;
                namespace BenchParallel;
                public record Order(List<int> Lines);
                public static partial class Reads
                {
                    [Step] public readonly partial record struct ReadOrder
                    {
                        private Order Execute() => new([1, 2, 3]);
                    }

                    [Step] public readonly partial record struct ReadItem(int Item)
                    {
                        private int Execute() => Item;
                    }
                }

                [Step] public readonly partial record struct ReadItems
                {
                    private IStep<ImmutableArray<int>> Execute()
                        => Reads.ReadOrder()
                            .Then(order => ParallelForEach(order.Lines, item => Reads.ReadItem(item), 2));
                }
                """,
                (CSharpParseOptions)_input.SyntaxTrees.First().Options,
                "ParallelForEach.cs"));
        // FOAM226 reports the synchronous body, which stays so to compare with ColdBuildWithForEach.
        _input = _input.WithOptions(
            _input.Options.WithSpecificDiagnosticOptions([
                new KeyValuePair<string, ReportDiagnostic>("FOAM226", ReportDiagnostic.Suppress)
            ]));
    }

    [IterationSetup(Target = nameof(ColdBuildWithWhenAll))]
    public void PrepareColdBuildWithWhenAll()
    {
        PrepareColdBuild();
        _input = _input.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(
                """
                using Foam;
                using static Foam.Flow;
                namespace BenchGroups;
                public static partial class Reads
                {
                    [Step] public readonly partial record struct ReadItem(int Item)
                    {
                        private int Execute() => Item;
                    }
                }

                [Step] public readonly partial record struct ReadGroup
                {
                    private IStep<int> Execute()
                        => WhenAll(
                            Reads.ReadItem(1),
                            WhenAll(Reads.ReadItem(2), Reads.ReadItem(3)).Map((a, b) => a + b),
                            Reads.ReadItem(4))
                            .Map((a, b, c) => a + b + c);
                }
                """,
                (CSharpParseOptions)_input.SyntaxTrees.First().Options,
                "WhenAll.cs"));
    }

    [IterationSetup(Target = nameof(ColdBuildWithValidate))]
    public void PrepareColdBuildWithValidate()
    {
        PrepareColdBuild();
        _input = _input.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(
                """
                using Foam;
                using static Foam.Flow;
                namespace BenchValidation;
                public sealed record Rejected;
                public static partial class Reads
                {
                    [Step] public readonly partial record struct ReadItem(int Value)
                    {
                        private Result<int> Execute() => Value > 0 ? Ok(Value) : Error(new Rejected());
                    }
                }

                [Step] public readonly partial record struct ReadGroup
                {
                    private IStep<int> Execute()
                        => Validate(
                            Reads.ReadItem(1),
                            Validate(Reads.ReadItem(2), Reads.ReadItem(3)).Map((a, b) => a + b),
                            Reads.ReadItem(4))
                            .Map((a, b, c) => a + b + c);
                }
                """,
                (CSharpParseOptions)_input.SyntaxTrees.First().Options,
                "Validate.cs"));
    }

    [IterationSetup(Target = nameof(ColdBuild))]
    public void PrepareColdBuild() => _input = CreateInput();

    [IterationSetup(Target = nameof(ColdBuildWithStepList))]
    public void PrepareColdBuildWithStepList() => _input = CreateStepListInput();

    [GlobalSetup(Target = nameof(SingleEdit))]
    public void PrepareEdit() => PrepareBaseline(CreateInput());

    [GlobalSetup(Target = nameof(SingleEditWithStepList))]
    public void PrepareEditWithStepList() => PrepareBaseline(CreateStepListInput());

    // Give each iteration a fresh compilation without advancing the baseline driver.
    [IterationSetup(Targets = [nameof(SingleEdit), nameof(SingleEditWithStepList)])]
    public void PrepareEditedCompilation()
    {
        _output = null!;
        _edited = CompilerWorkload.Edit(_input, EditKind.PrivateContract);
    }

    [Benchmark]
    public GeneratorDriver ColdBuild() => Generate(CompilerWorkload.CreateDriver(), _input);

    [Benchmark]
    public GeneratorDriver ColdBuildWithForEach() => Generate(CompilerWorkload.CreateDriver(), _input);

    [Benchmark]
    public GeneratorDriver ColdBuildWithParallelForEach() => Generate(CompilerWorkload.CreateDriver(), _input);

    [Benchmark]
    public GeneratorDriver ColdBuildWithWhenAll() => Generate(CompilerWorkload.CreateDriver(), _input);

    [Benchmark]
    public GeneratorDriver ColdBuildWithValidate() => Generate(CompilerWorkload.CreateDriver(), _input);

    [Benchmark]
    public GeneratorDriver ColdBuildWithStepList() => Generate(CompilerWorkload.CreateDriver(), _input);

    [Benchmark]
    public GeneratorDriver SingleEdit() => Generate(_baseline, _edited);

    [Benchmark]
    public GeneratorDriver SingleEditWithStepList() => Generate(_baseline, _edited);

    [GlobalCleanup(Target = nameof(ColdBuildWithStepList))]
    public void VerifyColdBuildWithStepList()
    {
        VerifyContracts(edited: false);
        VerifyStepList();
    }

    [GlobalCleanup(Target = nameof(SingleEditWithStepList))]
    public void VerifyEditWithStepList()
    {
        VerifyContracts(edited: true);
        VerifyStepList();
    }

    [GlobalCleanup(Target = nameof(ColdBuildWithWhenAll))]
    public void VerifyColdBuildWithWhenAll() => VerifyContracts(edited: false);

    [GlobalCleanup(Target = nameof(ColdBuildWithValidate))]
    public void VerifyColdBuildWithValidate() => VerifyContracts(edited: false);

    [GlobalCleanup(Target = nameof(ColdBuild))]
    public void VerifyColdBuild() => VerifyContracts(edited: false);

    [GlobalCleanup(Target = nameof(ColdBuildWithForEach))]
    public void VerifyColdBuildWithForEach() => VerifyContracts(edited: false);

    [GlobalCleanup(Target = nameof(ColdBuildWithParallelForEach))]
    public void VerifyColdBuildWithParallelForEach() => VerifyContracts(edited: false);

    [GlobalCleanup(Target = nameof(SingleEdit))]
    public void VerifyEdit() => VerifyContracts(edited: true);

    private CSharpCompilation CreateInput()
    {
        var input = CompilerWorkload.Create(RecordCount, compareCallers: true);
        if (RecursivePercent == 0)
        {
            return input;
        }

        // Replace two ordinary leaves per decade, leaving the edit and its error unions intact.
        var pairCount = RecordCount * RecursivePercent / 200;
        foreach (var tree in input.SyntaxTrees.Take((pairCount + 1) / 2))
        {
            var text = tree.GetText().ToString();
            var group = int.Parse(Path.GetFileNameWithoutExtension(tree.FilePath).AsSpan(5));
            for (var pair = group * 2; pair < Math.Min(group * 2 + 2, pairCount); pair++)
            {
                var first = pair * 10 + 2;
                var second = first + 1;
                text = ReplaceLeaf(text, first, second);
                text = ReplaceLeaf(text, second, first);
            }
            input = input.ReplaceSyntaxTree(tree, CSharpSyntaxTree.ParseText(text, (CSharpParseOptions)tree.Options,
                tree.FilePath));
        }
        return input;

        static string ReplaceLeaf(string text, int from, int to)
            => text.Replace(
                $"Load{from}(int Id) {{ private Result<int> Execute() => Ok(Id); }}",
                $"Load{from}(int Id) {{ private IStep<int> Execute() => Id <= 0 ? Ok(Id) : Load{to}(Id - 1); }}",
                StringComparison.Ordinal);
    }

    private CSharpCompilation CreateStepListInput()
        => CompilerWorkload.AddStepListEntries(CreateInput(), planCount: RecordCount / 20);

    private void PrepareBaseline(CSharpCompilation input)
    {
        _input = input;
        _baseline = CompilerWorkload
            .CreateDriver()
            .RunGeneratorsAndUpdateCompilation(_input, out var output, out var diagnostics);
        CompilerWorkload.Check(diagnostics);
        CompilerWorkload.Check(output.GetDiagnostics());
    }

    private GeneratorDriver Generate(GeneratorDriver driver, CSharpCompilation input)
    {
        var result = driver.RunGeneratorsAndUpdateCompilation(input, out _output, out var diagnostics);
        CompilerWorkload.Check(diagnostics);
        return result;
    }

    // The rows with a step list measure nothing new when the list or its entries are missing.
    private void VerifyStepList()
    {
        var list = _output
            .SyntaxTrees.Single(tree => tree.FilePath.EndsWith("Foam.StepList.g.cs", StringComparison.Ordinal))
            .ToString();

        // Seven leaves in ten have a service. The recursive pairs take some of them.
        var leaves = RecordCount * 7 / 10 - RecordCount * RecursivePercent / 100;
        if (list.Split(".__FoamServiceContract.Types").Length - 1 != leaves
            || list.Split(".Plan.Root)").Length - 1 != RecordCount / 20)
        {
            throw new InvalidOperationException("Unexpected step list entries.");
        }
    }

    private void VerifyContracts(bool edited)
    {
        CompilerWorkload.Check(_output.GetDiagnostics());
        for (var i = 9; i < RecordCount; i += 10)
        {
            var key = $"Area{i / 500}.Read{i}+Error";
            var error = _output.GetTypeByMetadataName(key) ?? throw new InvalidOperationException(key);
            var cases = error
                .GetTypeMembers("IUnionMembers")
                .Single()
                .GetMembers("Create")
                .Cast<IMethodSymbol>()
                .Select(create => create.Parameters[0].Type.Name)
                .ToHashSet();
            var local = edited && i == 9 ? "Changed0" : $"Missing{i - 9}";
            if (!cases.SetEquals([local, "Missing1"]))
            {
                throw new InvalidOperationException($"Unexpected errors for {key}.");
            }
        }
    }
}

[MemoryDiagnoser]
public class RecursiveErrorRingBenchmarks
{
    private CSharpCompilation _input = null!;
    private CSharpCompilation _edited = null!;
    private GeneratorDriver _baseline = null!;
    private Compilation _output = null!;

    [Params(10, 20, 50, 100, 200)]
    public int MemberCount { get; set; }

    [IterationSetup(Target = nameof(ColdBuild))]
    public void PrepareColdBuild() => _input = CreateInput();

    [GlobalSetup(Target = nameof(SingleEdit))]
    public void PrepareEdit()
    {
        _input = CreateInput();
        _baseline = Generate(CompilerWorkload.CreateDriver(), _input);
        VerifyOutput();
    }

    [IterationSetup(Target = nameof(SingleEdit))]
    public void PrepareEditedCompilation()
    {
        var before = _input.SyntaxTrees.Single();
        var after = CSharpSyntaxTree.ParseText(
            before.ToString().Replace("value + 1", "value + 2", StringComparison.Ordinal),
            (CSharpParseOptions)before.Options,
            before.FilePath);
        _edited = _input.ReplaceSyntaxTree(before, after);
        _output = null!;
    }

    [Benchmark]
    public GeneratorDriver ColdBuild() => Generate(CompilerWorkload.CreateDriver(), _input);

    [Benchmark]
    public GeneratorDriver SingleEdit() => Generate(_baseline, _edited);

    [GlobalCleanup(Targets = [nameof(ColdBuild), nameof(SingleEdit)])]
    public void VerifyOutput() => CompilerWorkload.Check(_output.GetDiagnostics());

    private GeneratorDriver Generate(GeneratorDriver driver, CSharpCompilation input)
    {
        var result = driver.RunGeneratorsAndUpdateCompilation(input, out _output, out var diagnostics);
        CompilerWorkload.Check(diagnostics);
        return result;
    }

    private CSharpCompilation CreateInput()
    {
        var source = new StringBuilder(
            "using Foam;\nusing static Foam.Flow;\nnamespace Ring;\npublic static partial class Members\n{\n");
        for (var i = 0; i < MemberCount; i++)
        {
            var next = (i + 1) % MemberCount;
            var parameter = i == 0 ? "value" : "v";
            source.AppendLine(
                $$"""
                [Step] public partial record F{{i}}(int N)
                {
                    private Result<int> Execute() => N == {{i}} ? Error(new E{{i}}()) : Ok(N);
                }
                [Step] public partial record R{{i}}(int N)
                {
                    private IStep<int> Execute() => N <= 0
                        ? Members.F{{i}}(N)
                        : Members.R{{next}}(N - 1).Map({{parameter}} => {{parameter}} + 1);
                }
                """);
        }

        source.AppendLine("}");
        for (var i = 0; i < MemberCount; i++)
        {
            source.AppendLine($"public record E{i};");
        }

        var template = CompilerWorkload.Create(10);
        var tree = CSharpSyntaxTree.ParseText(
            source.ToString(),
            (CSharpParseOptions)template.SyntaxTrees.First().Options,
            "Ring.cs");
        return template.RemoveAllSyntaxTrees().AddSyntaxTrees(tree);
    }
}
