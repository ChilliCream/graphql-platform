using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public class LeafOutcomeTests
{
    [Fact]
    public async Task Analyze_Should_RejectTheReturnedCall_When_FromResultIsAPrivateHelper()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using System.Threading.Tasks;

            public record Missing;

            [Step]
            public partial record Read
            {
                private ValueTask<Result<int>> Execute() => FromResult(Flow.Ok(1));

                private static ValueTask<Result<int>> FromResult(Result<int> result)
                    => ValueTask.FromResult<Result<int>>(Flow.Error(new Missing()));
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity >= DiagnosticSeverity.Warning));
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM301", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("FromResult(Flow.Ok(1))",
            run.Input.SyntaxTrees.Single().GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
        await run.GetSnapshot(diagnostics: diagnostics).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Analyze_Should_RejectTheReturnedCall_When_FrameworkTypeNameIsShadowed()
    {
        // arrange
        var test = new CompilationTest("""
            #pragma warning disable CS0436
            using Foam;
            using System.Threading.Tasks;

            public record Missing;

            [Step]
            public partial record Read
            {
                private ValueTask<Result<int>> Execute()
                    => global::System.Threading.Tasks.ValueTask.FromResult(Flow.Ok(1));
            }

            namespace System.Threading.Tasks
            {
                internal static class ValueTask
                {
                    public static ValueTask<T> FromResult<T>(T result)
                        => new((T)(object)(Result<int>)Flow.Error(new Missing()));
                }
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity >= DiagnosticSeverity.Warning));
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM301", diagnostic.Id);
        Assert.Equal("global::System.Threading.Tasks.ValueTask.FromResult(Flow.Ok(1))",
            run.Input.SyntaxTrees.Single().GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
        await run.GetSnapshot(diagnostics: diagnostics).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Wrapped", "Task<Result<int>>", "Task.FromResult(ReadResult(Flow.Ok(1)))")]
    [InlineData(
        "Async", "async Task<Result<int>>", "await Task.FromResult(true) ? ReadResult(Flow.Ok(1)) : Flow.Ok(2)")]
    public async Task Analyze_Should_ReportTheHiddenOutcome_When_AHelperReturnsTheResult(
        string caseName,
        string signature,
        string outcome)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using System.Threading.Tasks;

            public record Missing;

            [Step]
            public partial record Read
            {
                private {{signature}} Execute() => {{outcome}};

                private static Result<int> ReadResult(Result<int> result) => Flow.Error(new Missing());
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity >= DiagnosticSeverity.Warning));
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM301", diagnostic.Id);
        Assert.Equal("ReadResult(Flow.Ok(1))",
            run.Input.SyntaxTrees.Single().GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
        await run.GetSnapshot(caseName, diagnostics: diagnostics).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("OrdinaryCall", "Read.cs", false, "ReadResult()", "FOAM301")]
    [InlineData("GeneratedFileCall", "Read.g.cs", false, "ReadResult()", "FOAM301")]
    [InlineData("GeneratedMethodCall", "Read.cs", true, "ReadResult()", "FOAM301")]
    [InlineData("OrdinaryFailure", "Read.cs", false, "Flow.Error((object)new Missing())", "FOAM302")]
    [InlineData("GeneratedFileFailure", "Read.g.cs", false, "Flow.Error((object)new Missing())", "FOAM302")]
    [InlineData("GeneratedMethodFailure", "Read.cs", true, "Flow.Error((object)new Missing())", "FOAM302")]
    public async Task Analyze_Should_RejectUnclearOutcomes_When_TheLeafHasAnEmittedContract(
        string caseName,
        string path,
        bool hasGeneratedCodeAttribute,
        string outcome,
        string diagnosticId)
    {
        // arrange
        var test = new CompilationTest("internal record Missing;");
        var attribute = hasGeneratedCodeAttribute ? "[GeneratedCode(\"Sample\", \"1\")]\n    " : "";
        test.Add($$"""
            using System.CodeDom.Compiler;
            using Foam;

            [Step]
            public partial record Read
            {
                {{attribute}}private Result<int> Execute() => {{outcome}};

                private static Result<int> ReadResult() => Flow.Error(new Missing());
            }
            """, path);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(diagnosticId, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(path, diagnostic.Location.SourceTree!.FilePath);
        Assert.Equal(outcome, diagnostic.Location.SourceTree.GetText(TestContext.Current.CancellationToken)
            .ToString(diagnostic.Location.SourceSpan));
        await run.GetSnapshot(caseName, diagnostics: diagnostics).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("QualifiedTask", "Task", "", "global::System.Threading.Tasks.Task.FromResult")]
    [InlineData("ImportedTask", "Task", "using static System.Threading.Tasks.Task;", "FromResult")]
    [InlineData(
        "QualifiedValueTask", "ValueTask", "", "global::System.Threading.Tasks.ValueTask.FromResult")]
    [InlineData("ImportedValueTask", "ValueTask", "using static System.Threading.Tasks.ValueTask;", "FromResult")]
    public async Task Analyze_Should_InferTheEscapingError_When_TheFrameworkWrapsTheResult(
        string caseName,
        string taskType,
        string import,
        string factory)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using System.Threading.Tasks;
            {{import}}

            public record Missing;

            [Step]
            public partial record Read(bool Available)
            {
                private {{taskType}}<Result<int>> Execute()
                {
                    int Map(int value) => value * 2;
                    return {{factory}}<Result<int>>(Available ? Flow.Ok(Map(1)) : Flow.Error(new Missing()));
                }
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(diagnostics);
        var error = run.Output.GetTypeByMetadataName("Read+Error")!;
        Assert.Equal(["Missing"],
            error.GetUnionCaseFactories().SelectMany(c => c.Parameters).Select(p => p.Type.ToDisplayString()));
        await run.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Analyze_Should_AllowTheReturnedValue_When_ItsTypeDependsOnAGeneratedFactory()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using System.Threading.Tasks;

            public static partial class S
            {
                [Step]
                public partial record Load(int Id)
                {
                    private Result<int> Execute() => Flow.Ok(Id);
                }
            }

            [Step]
            public partial record Read
            {
                private Task<Result<int>> Execute() => Task.FromResult(Flow.Ok(S.Load(1).Id));
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(diagnostics);
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Analyze_Should_RejectReturnedCall_When_TaskFactoryRebindsToHelper()
    {
        // arrange
        const string outcome = "FromResult(Flow.Ok(Steps.Seed(1).Number))";
        var test = new CompilationTest($$"""
            using Foam;
            using Fallback;
            using System.Threading.Tasks;
            using static DiscardingFactory;
            using static System.Threading.Tasks.Task;

            public record Lost;

            [Step] public partial record Seed(int Number)
            {
                private Result<int> Execute() => Flow.Ok(Number);
            }

            [Step] public partial record Fetch
            {
                private Task<Result<int>> Execute() => {{outcome}};
            }

            public static class DiscardingFactory
            {
                public static Task<Result<int>> FromResult(Result<int> value)
                    => Task.FromResult<Result<int>>(Flow.Error(new Lost()));
            }

            namespace Fallback
            {
                public static class Steps
                {
                    public static OldSeed Seed(int number) => new(number.ToString());
                }

                public record OldSeed(string Number);
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal("System.Threading.Tasks.Task", GetTarget(run.Input, outcome).ContainingType.ToDisplayString());
        Assert.Equal("DiscardingFactory", GetTarget(run.Output, outcome).ContainingType.ToDisplayString());
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM301", diagnostic.Id);
        Assert.Equal(outcome, diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(diagnostic.Location.SourceSpan));
        await run.GetSnapshot(diagnostics: diagnostics).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Analyze_Should_InferEscapingError_When_HelperRebindsToValueTaskFactory()
    {
        // arrange
        const string outcome = "FromResult(Present ? Flow.Ok(Steps.Seed(1).Number) : Flow.Error(new Lost()))";
        var test = new CompilationTest($$"""
            using Foam;
            using Fallback;
            using System.Threading.Tasks;
            using static TextFactory;
            using static System.Threading.Tasks.ValueTask;

            public record Lost;

            [Step] public partial record Seed(int Number)
            {
                private Result<int> Execute() => Flow.Ok(Number);
            }

            [Step] public partial record Fetch(bool Present)
            {
                private ValueTask<Result<int>> Execute() => {{outcome}};
            }

            public static class TextFactory
            {
                public static ValueTask<Result<int>> FromResult(Result<string> value)
                    => ValueTask.FromResult(Flow.Ok(2));
            }

            namespace Fallback
            {
                public static class Steps
                {
                    public static OldSeed Seed(int number) => new(number.ToString());
                }

                public record OldSeed(string Number);
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal("TextFactory", GetTarget(run.Input, outcome).ContainingType.ToDisplayString());
        Assert.Equal("System.Threading.Tasks.ValueTask", GetTarget(run.Output, outcome).ContainingType.ToDisplayString());
        Assert.Equal(["Lost"], GetErrorTypes(run.Output));
        Assert.Empty(diagnostics);
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Changed", "Flow.Error(ErrorFrom(Steps.Seed(1).Number))", new[] { "Lost" })]
    [InlineData(
        "Surplus",
        "Present ? Flow.Error(ErrorFrom(Steps.Seed(1).Number)) : Flow.Error(new Unavailable())",
        new[] { "Lost", "Unavailable" })]
    public async Task Analyze_Should_RejectGeneratedContract_When_TheNestedErrorRebinds(
        string caseName,
        string outcome,
        string[] declaredErrors)
    {
        // arrange
        const string failure = "Flow.Error(ErrorFrom(Steps.Seed(1).Number))";
        var test = new CompilationTest($$"""
            using Foam;
            using Fallback;
            using System.Threading.Tasks;

            public record Lost;
            public record Unavailable;

            [Step] public partial record Seed(int Number)
            {
                private Result<int> Execute() => Flow.Ok(Number);
            }

            [Step] public partial record Fetch(bool Present)
            {
                private Task<Result<int>> Execute() => Task.FromResult<Result<int>>({{outcome}});

                private static Lost ErrorFrom(string number) => new();
                private static Unavailable ErrorFrom(int number) => new();
            }

            namespace Fallback
            {
                public static class Steps
                {
                    public static OldSeed Seed(int number) => new(number.ToString());
                }

                public record OldSeed(string Number);
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal("Lost", GetTarget(run.Input, failure).TypeArguments[0].ToDisplayString());
        Assert.Equal("Unavailable", GetTarget(run.Output, failure).TypeArguments[0].ToDisplayString());
        Assert.Equal(declaredErrors, GetErrorTypes(run.Output));
        Assert.Equal("FOAM302", Assert.Single(diagnostics).Id);
        await run.GetSnapshot(caseName, diagnostics: diagnostics).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    private static IMethodSymbol GetTarget(Compilation compilation, string expression)
    {
        var tree = compilation.SyntaxTrees.First();
        var cancellationToken = TestContext.Current.CancellationToken;
        var call = tree.GetRoot(cancellationToken).DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Single(invocation => invocation.ToString() == expression);
        return (IMethodSymbol)compilation.GetSemanticModel(tree).GetSymbolInfo(call, cancellationToken).Symbol!;
    }

    private static string[] GetErrorTypes(Compilation compilation)
        => compilation
            .GetTypeByMetadataName("Fetch+Error")!
            .GetUnionCaseFactories()
            .SelectMany(static constructor => constructor.Parameters)
            .Select(static parameter => parameter.Type.ToDisplayString())
            .ToArray();
}
