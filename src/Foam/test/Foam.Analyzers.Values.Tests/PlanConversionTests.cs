using System.Reflection;
using System.Runtime.Loader;
using Foam.Analyzers.Analyzers;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class PlanConversionTests
{
    private const string Library = """
        using Foam;
        using static Foam.Flow;

        namespace Conversions;

        public sealed record Missing;

        public static partial class S
        {
            [Step]
            public sealed partial record Start(int Value)
            {
                private int Execute() => Value;
            }

            [Step]
            public sealed partial record WithResultConversion(int Value)
            {
                private int Execute() => -Value;

                public static implicit operator Result<int>(WithResultConversion step) => Ok(step.Value + 100);
            }

            [Step]
            public sealed partial record Destination(int Value)
            {
                private int Execute() => Value;
            }

            [Step]
            public sealed partial record WithStepConversion(int Value)
            {
                private int Execute() => -Value;

                public static implicit operator Destination(WithStepConversion step) => new(step.Value + 100);
            }

            [Step]
            public sealed partial record Own(int Value)
            {
                private int Execute() => -Value;
            }

            [Step]
            public sealed partial record Goal(int Value)
            {
                private int Execute() => Value;

                public static implicit operator Goal(Own step) => new(step.Value + 100);
            }
        }

        public abstract record Root(int Value)
        {
            public static implicit operator S.Destination(Root step) => new(step.Value + 100);
        }

        public static partial class S
        {
            [Step]
            public sealed partial record FromRoot(int Id) : Root(Id)
            {
                private int Execute() => -Id;
            }
        }

        public abstract record ResultRoot(int Value)
        {
            public static implicit operator Result<int>(ResultRoot step) => Ok(step.Value + 100);
        }

        public static partial class S
        {
            [Step]
            public sealed partial record FromResultRoot(int Id) : ResultRoot(Id)
            {
                private int Execute() => -Id;
            }

            [Step]
            public sealed partial record WithNullableConversion(int Value)
            {
                private int Execute() => -Value;

                public static implicit operator Result<int>?(WithNullableConversion step) => Ok(step.Value + 100);
            }

            [Step]
            public sealed partial record WithExplicitConversion(int Value)
            {
                private int Execute() => -Value;

                public static explicit operator Destination(WithExplicitConversion step) => new(step.Value + 100);
            }

            [Step]
            public sealed partial record Reject
            {
                private Result<int> Execute() => Error(new Missing());
            }

            [Step]
            public sealed partial record Pass(IStep<int> Child)
            {
                private IStep<int> Execute() => Child;
            }
        }
        """;

    private const string Converted = "WithResultConversion(Id)";
    private const string Branch = "Flag ? " + Converted + " : Ok(Id)";
    private const string Explicit = "(S.Destination)WithExplicitConversion(Id)";

    public static MatrixTheoryData<(string Body, string Site), bool> PlanPositions
        => new(
            [
                ("from x in Start(Id) select " + Branch, Converted),
                ("from x in Start(Id) from value in " + Branch + " select value", Converted),
                ("Start(Id).Then(_ => " + Branch + ")", Converted),
                ("Start(Id).Do(_ => " + Branch + ")", Converted),
                ("WhenAll(" + Branch + ", Start(Id)).Map(values => values.Item1)", Converted),
                ("Reject().OrElse(_ => " + Branch + ")", Converted),
                ("ForEach(new[] { Id }, _ => " + Branch + ").Map(values => values[0])", Converted),
                ("Using(Ok(new MemoryStream()), _ => " + Branch + ")", Converted),
                ("Pass(" + Branch + ")", Converted),
                ("new S.Pass(" + Branch + ")", Converted),
                (Branch, Converted),
                ("Flag ? WithStepConversion(Id) : Destination(Id)", "WithStepConversion(Id)"),
                ("Flag ? Own(Id) : Goal(Id)", "Own(Id)"),
                ("Flag ? FromRoot(Id) : Destination(Id)", "FromRoot(Id)"),
                ("Start(Id).Then<int, int>(x => Flag ? FromRoot(x) : Destination(x))", "FromRoot(x)"),
                ("(IStep<int>)" + Explicit, Explicit),
                ("Start(Id).Then(_ => " + Explicit + ")", Explicit)
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(PlanPositions))]
    public async Task Analyze_Should_ReportTheOperator_When_AnAuthoredConversionChangesARunStep(
        (string Body, string Site) position,
        bool referenced)
    {
        // arrange
        var library = CreateLibrary(referenced);
        var run = Compile(position.Body, library);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        var diagnostic = Assert.Single(issues, static issue => issue.Id == "FOAM206");
        Assert.Contains("operator", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.Contains("without calling that operator", diagnostic.GetMessage(), StringComparison.Ordinal);
        var token = TestContext.Current.CancellationToken;
        Assert.Equal("Steps.cs", diagnostic.Location.SourceTree!.FilePath);
        Assert.Equal(
            position.Site,
            diagnostic.Location.SourceTree.GetText(token).ToString(diagnostic.Location.SourceSpan));
    }

    [Theory]
    [InlineData("from x in Start(Id) select Flag ? Ok(WithResultConversion(x)) : Ok(x)", -7)]
    [InlineData("Start(Id).Map(x => ((Result<int>)WithResultConversion(x)).Value)", 107)]
    [InlineData("Start(Id).Map(x => ((S.Destination)WithExplicitConversion(x)).Value)", 107)]
    public async Task Run_Should_KeepTheAuthoredOperator_When_ThePlanOnlyRunsUnconvertedSteps(string body, int expected)
    {
        // arrange
        var library = CreateLibrary(referenced: true);
        var run = Compile(body, library);

        // act
        var issues = await run.AnalyzeAsync();
        var results = await RunAsync(run, library!);

        // assert
        Assert.Empty(issues);
        Assert.Equal([expected, expected], results);
    }

    [Theory]
    [InlineData("FromResultRoot")]
    [InlineData("WithNullableConversion")]
    public async Task Run_Should_UseTheGeneratedOperator_When_TheAuthoredOperatorHasDifferentTypes(string factory)
    {
        // arrange
        var library = CreateLibrary(referenced: true);
        var run = Compile($"from x in Start(Id) select Flag ? {factory}(x) : Ok(x)", library);
        var token = TestContext.Current.CancellationToken;
        var tree = run.Input.SyntaxTrees.Single();
        var model = run.Output.GetSemanticModel(tree);
        var arm = tree.GetRoot(token).DescendantNodes().OfType<ConditionalExpressionSyntax>().Single().WhenTrue;

        // act
        var issues = await run.AnalyzeAsync();
        var results = await RunAsync(run, library!);

        // assert
        Assert.Empty(issues);
        Assert.True(
            CompositionOperations.IsGeneratedResultConversion(
                model.GetConversion(arm, token).MethodSymbol,
                KnownTypeSymbols.GetOrCreate(run.Output)));
        run.AssertNoResultUseInPlan();
        Assert.Equal([-7, -7], results);
    }

    private static RunResult? CreateLibrary(bool referenced)
        => referenced ? new CompilationTest(Library, "Conversions", withImplementationOutput: true).Run() : null;

    private static RunResult Compile(string body, RunResult? library)
    {
        var test = new CompilationTest(
            $$"""
            using System.IO;
            using System.Threading.Tasks;
            using Foam;
            using Foam.Testing;
            using Conversions;
            using static Conversions.SExtensions;
            using static Foam.Flow;

            namespace App;

            [Step]
            public sealed partial record Caller(int Id, bool Flag)
            {
                private IStep<int> Execute() => {{body}};

                public static async Task<int[]> Probe()
                {
                    var step = new Caller(7, true);
                    var compiled = await StepRuntime.Default.RunAsync(Plan, step, default);
                    var walked = await StepRuntime.Default.RunAsync(Plan.WithoutCompiledMethods(), step, default);
                    return [compiled.Value, walked.Value];
                }
            }
            """,
            reference: library?.EmitReference(),
            withImplementationOutput: true,
            withTesting: true);
        if (library is null)
        {
            test.Add(Library, "Library.cs");
        }
        return test.Run(allowAuthoredErrors: true);
    }

    private static async Task<int[]> RunAsync(RunResult run, RunResult library)
    {
        var context = new AssemblyLoadContext(nameof(PlanConversionTests), isCollectible: true);
        try
        {
            Load(library);
            var method = Load(run).GetType("App.Caller", throwOnError: true)!.GetMethod("Probe")!;
            return await (Task<int[]>)method.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }

        Assembly Load(RunResult source)
        {
            using var image = new MemoryStream();
            var result = source.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
            image.Position = 0;
            return context.LoadFromStream(image);
        }
    }
}
