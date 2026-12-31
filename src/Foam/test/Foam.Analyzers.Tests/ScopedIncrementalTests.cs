using System.Collections;
using Microsoft.CodeAnalysis;
using static Microsoft.CodeAnalysis.IncrementalStepRunReason;

namespace Foam.Analyzers.Tests;

public class ScopedIncrementalTests
{
    private const string Steps = """
        using Foam;
        using static Foam.Flow;
        namespace Area;

        public sealed record Missing;
        public sealed record Gone;

        public static partial class S
        {
            [Step] public readonly partial record struct Leaf(int Id)
            {
                private Result<int> Execute() => Id > 0 ? Ok(Id) : Error(new Missing());
            }

            [Step] public partial record Load(int Id)
            {
                private IStep<int> Execute() => global::Area.S.Leaf(Id);
            }
        }
        """;

    [Theory]
    [InlineData("global::Area.S.Load(Id)", false)]
    [InlineData("new global::Area.S.Load(Id)", false)]
    [InlineData("global::Area.S.Seed(Id).Wrap()", true)]
    public void Generate_Should_ReuseOtherNamespaceBindings_When_AContractWithARepeatedNameChanges(
        string expression,
        bool withExtension)
    {
        // arrange
        var source = Steps + $$"""

            [Step] public partial record Read(int Id)
            {
                private IStep<int> Execute() => {{expression}};
            }
            """;
        if (withExtension)
        {
            source = "using AreaTransforms;\n" + source + """

                public static partial class S
                {
                    [Step] public partial record Seed(int Id)
                    {
                        private Result<int> Execute() => Ok(Id);
                    }
                }
                """;
        }
        var test = new CompilationTest(source);
        test.Add(source.Replace("Area", "Other", StringComparison.Ordinal), "Other.cs");
        if (withExtension)
        {
            const string wrapper = """
                using Foam;
                using Area;
                namespace AreaTransforms;

                public static partial class S
                {
                    [Step] public partial record Wrap(IStep<int> Child)
                    {
                        private IStep<int> Execute() => Child.Then(id => global::Area.S.Load(id));
                    }
                }
                """;
            test.Add(wrapper, "AreaTransforms.cs");
            test.Add(wrapper.Replace("Area", "Other", StringComparison.Ordinal), "OtherTransforms.cs");
        }
        test.Run().AssertValid();

        // act
        test.Replace("Steps.cs", source.Replace("new Missing()", "new Gone()", StringComparison.Ordinal));
        var edited = test.Run();

        // assert
        edited.AssertValid();
        Assert.Equal([["Area.Gone"], ["Other.Missing"]], new[] { "Area.Read", "Other.Read" }
            .Select(name => GetErrors(edited, name)));
        Assert.Equal((1, 1), (edited.Count("Foam.Bind.Root", Modified), edited.Count("Foam.Bind.Root", Cached)));
        Assert.Equal(Sources(test.RunFresh()), Sources(edited));
    }

    [Fact]
    public async Task Generate_Should_ReuseIndependentAnalyses_When_LinksChangeInConcurrentForks()
    {
        // arrange
        const string readers = """
            using Foam;
            namespace Area;

            public static partial class S
            {
                [Step] public partial record Next(int Id)
                {
                    private IStep<int> Execute() => global::Area.S.Load(Id);
                }
            }

            [Step] public partial record Read(int Id)
            {
                private IStep<int> Execute() => global::Area.S.Next(Id);
            }
            """;
        var other = Steps.Replace("Area", "Other", StringComparison.Ordinal);
        var original = new CompilationTest(Steps);
        original.Add(other, "Other.cs");
        original.Add(readers, "Area.Read.cs");
        original.Add(readers.Replace("Area", "Other", StringComparison.Ordinal), "Other.Read.cs");
        var before = original.Run();
        var oneEdit = original.Fork();
        var left = original.Fork();
        var right = original.Fork();
        var gone = Steps.Replace("new Missing()", "new Gone()", StringComparison.Ordinal);

        // act
        oneEdit.Replace("Steps.cs", gone);
        var one = oneEdit.Run();
        left.Replace("Steps.cs", gone);
        right.Replace("Other.cs", other.Replace("new Missing()", "new Gone()", StringComparison.Ordinal));
        var token = TestContext.Current.CancellationToken;
        var edits = await Task.WhenAll(Task.Run(left.Run, token), Task.Run(right.Run, token));
        var fresh = new[] { left.RunFresh(), right.RunFresh() };

        // assert
        Assert.Equal([], edits.SelectMany(run => run.GeneratorDiagnostics.Concat(run.Output.GetDiagnostics()))
            .Where(issue => issue.Severity >= DiagnosticSeverity.Warning).Select(issue => issue.ToString()));
        Assert.Equal([["Area.Gone", "Other.Missing"], ["Area.Missing", "Other.Gone"]],
            edits.Select(run => GetErrors(run, "Area.Read").Concat(GetErrors(run, "Other.Read")).ToArray()));
        Assert.Equal((1, 2),
            (CountRevised(before, one, "Foam.Dependencies"), CountRevised(before, one, "Foam.Link")));
        Assert.Equal(fresh.Select(Sources), edits.Select(Sources));
    }

    [Fact]
    public void Generate_Should_RegroupTheLinkedStep_When_ItMovesToItsCallerFile()
    {
        // arrange
        const string header = "using Foam; namespace Area;\n";
        const string next = """
            public static partial class S
            {
                [Step] public partial record Next(int Id)
                {
                    private IStep<int> Execute() => global::Area.S.Load(Id);
                }
            }
            """;
        const string reader = """
            [Step] public partial record Read(int Id)
            {
                private IStep<int> Execute() => global::Area.S.Next(Id);
            }
            """;
        var test = new CompilationTest(Steps);
        test.Add(header + string.Join("\n", Enumerable.Range(0, 128).Select(i =>
            $"[Step] public partial record Pad{i} {{ private Result<int> Execute() => Flow.Ok({i}); }}")), "Padding.cs");
        test.Add(header + next, "Next.cs");
        test.Add(header + reader, "Read.cs");
        var before = test.Run();

        // act
        test.Remove("Next.cs");
        test.Replace("Read.cs", header + reader + "\n" + next);
        test.Replace("Steps.cs", Steps.Replace("new Missing()", "new Gone()", StringComparison.Ordinal));
        var edited = test.Run();

        // assert
        edited.AssertValid();
        Assert.Equal((5, 4), (CountDeclarationFiles(before), CountDeclarationFiles(edited)));
        Assert.Equal(3, edited.Result.GeneratedSources.Length - CountDeclarationFiles(edited));
        Assert.Equal(["Area.Gone"], GetErrors(edited, "Area.Read"));
        Assert.Equal(Sources(test.RunFresh()), Sources(edited));
    }

    [Theory]
    [InlineData("When(x, Ok((false is var x) && x ? default(Unit) : default(Unit)))")]
    [InlineData("When(condition: x, action: Ok((false is var x) && x ? default(Unit) : default(Unit)))")]
    [InlineData("When(x, Ok(Check(out var x) ? default(Unit) : default(Unit)))")]
    public async Task Generate_Should_ReportTheAuthoredShadowing_When_TheEditedActionDeclaresTheParameterName(
        string call)
    {
        // arrange
        const string originalCall = "When(x, Ok(default(Unit)))";
        const string useBeforeDeclarationMessage = "Cannot use local variable 'x' before it is declared";
        const string shadowingMessage = "A local or parameter named 'x' cannot be declared in this scope "
            + "because that name is used in an enclosing local scope to define a local or parameter";
        const string source = """
            using Foam;
            using static Foam.Flow;
            namespace Area;

            [Step]
            public partial record Inspect
            {
                private static bool Check(out bool value)
                {
                    value = false;
                    return value;
                }

                private IStep<Unit> Execute()
                    => Ok(true).Then(x => When(x, Ok(default(Unit))));
            }
            """;
        var test = new CompilationTest(source);
        var original = test.Run();

        // act
        test.Replace("Steps.cs", source.Replace(originalCall, call, StringComparison.Ordinal));
        var edited = test.Run();
        var fresh = test.RunFresh();
        test.Replace("Steps.cs", source);
        var repaired = test.Run();
        var diagnostics = await Task.WhenAll(new[] { original, edited, repaired }.Select(Diagnostics));

        // assert
        Assert.Equal(
            new (string Id, string Message)[][]
            {
                [],
                [("CS0841", useBeforeDeclarationMessage), ("CS0136", shadowingMessage)],
                []
            },
            diagnostics.Select(run => run.Select(diagnostic => (diagnostic.Id, diagnostic.GetMessage())).ToArray()));
        Assert.Equal(Sources(fresh), Sources(edited));
        Assert.Equal((await Diagnostics(fresh)).Select(diagnostic => diagnostic.ToString()),
            diagnostics[1].Select(diagnostic => diagnostic.ToString()));
        Assert.Equal(Sources(original), Sources(repaired));

        static async Task<Diagnostic[]> Diagnostics(RunResult run)
            => (await run.AnalyzeAsync()).Concat(run.Output.GetDiagnostics())
                .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning
                    && (diagnostic.Location.SourceTree is null || run.Input.ContainsSyntaxTree(diagnostic.Location.SourceTree))).ToArray();
    }

    private static int CountDeclarationFiles(RunResult run)
        => run.Result.GeneratedSources.Count(file => !file.HintName.StartsWith("Foam.PlanNodes.", StringComparison.Ordinal));

    private static IEnumerable<string> GetErrors(RunResult result, string step)
        => result
            .Output.GetTypeByMetadataName(step + "+Error")!
            .GetUnionCaseFactories()
            .SelectMany(constructor => constructor.Parameters)
            .Select(parameter => parameter.Type.ToDisplayString());

    private static (string Hint, string Text)[] Sources(RunResult result)
        => result.Result.GeneratedSources.Select(source => (source.HintName, source.SourceText.ToString())).ToArray();

    private static int CountRevised(RunResult before, RunResult after, string stage)
    {
        var original = GetValues(before, stage).ToHashSet(ReferenceEqualityComparer.Instance);
        return GetValues(after, stage).Count(value => !original.Contains(value));

        static IEnumerable<object> GetValues(RunResult run, string stage)
            => ((IEnumerable)run.Result.TrackedSteps[stage].Single().Outputs.Single().Value).Cast<object>();
    }
}
