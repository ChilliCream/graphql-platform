using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class PrivateStepDiagnosticTests
{
    [Fact]
    public async Task Analyze_Should_GiveACompilableResultFix_When_StepHasWrittenTypeArguments()
    {
        // arrange
        const string wrong = "Step<Store>((Store store) => Task.FromResult(Id == 0 ? Error(new Missing()) : Ok()))";
        const string fixedBody =
            "Step(Task<Result<Unit>> (Store store) => Task.FromResult(Id == 0 ? Error(new Missing()) : Ok()))";
        const string source = """
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            namespace Shop;
            public sealed class Store;
            public sealed class Missing;
            [Step] public sealed partial record AddKey(int Id)
            {
                private IStep<Unit> Execute() => Write();
                private IStep<Unit> Write() => BODY;
            }
            """;

        // act
        var diagnostics = await new CompilationTest(source.Replace("BODY", wrong, StringComparison.Ordinal))
            .Run()
            .AnalyzeAsync();
        var repaired = new CompilationTest(source.Replace("BODY", fixedBody, StringComparison.Ordinal)).Run();

        // assert
        var issue = Assert.Single(diagnostics);
        Assert.Equal("FOAM301", issue.Id);
        Assert.Equal(
            "'Shop.AddKey.Write' drops 'Error(new Missing())' because its lambda does not return a result. "
                + "Write 'Task<Result<Unit>>' as the return type of the lambda and remove the type arguments from 'Step'."
                + DiagnosticMessages.Docs("FOAM301"),
            issue.GetMessage());
        repaired.AssertValid();
        Assert.Empty(await repaired.AnalyzeAsync());
    }

    [Fact]
    public async Task Analyze_Should_NameThePrivateMethod_When_ItsOutcomeIsUnclear()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            namespace Shop;
            [Step] public sealed partial record AddKey
            {
                private IStep<int> Execute() => Read();
                private static IStep<int> Read() => Step(() => GetResult());
                private static Result<int> GetResult() => Ok(1);
            }
            """);

        // act
        var issues = await test.Run().AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM301", issue.Id);
        Assert.Equal(
            "'Shop.AddKey.Read' returns an unclear outcome. Found 'GetResult()' on the 'expression body' path. "
                + "Return an explicit Foam outcome: use 'Ok(value)' for success or 'Error(error)' for failure, with the actual payload. "
                + "Do not return a default result."
                + DiagnosticMessages.Docs("FOAM301"),
            issue.GetMessage());
    }

    [Fact]
    public async Task Analyze_Should_GiveACompilableConditionFix_When_RequiresIsOnALambdaParameter()
    {
        // arrange
        const string source = """
            using Foam;
            using static Foam.Flow;
            namespace Shop;
            public sealed class CanWrite;
            public sealed class Store { public int Read(int value) => value; }
            [Step] public sealed partial record AddKey
            {
                private IStep<int> Execute() => from value in Ok(1) where Check(value)
                                                from result in Read(value) select result;
                private static IStep<Unit> Check([Proves<CanWrite>] int value) => Step(() => Ok());
                private static IStep<int> Read(INPUT int value) => Step((CALLBACK Store store) => store.Read(value));
            }
            """;
        const string requires = "[Requires<CanWrite>]";
        var original = new CompilationTest(
            source
                .Replace("INPUT ", "", StringComparison.Ordinal)
                .Replace("CALLBACK", requires, StringComparison.Ordinal));
        var repaired = new CompilationTest(
            source
                .Replace("INPUT", requires, StringComparison.Ordinal)
                .Replace("CALLBACK ", "", StringComparison.Ordinal)).Run();

        // act
        var diagnostics = await original.Run().AnalyzeAsync();

        // assert
        var issue = Assert.Single(diagnostics);
        Assert.Equal("FOAM405", issue.Id);
        Assert.Equal(
            "A lambda parameter cannot declare a Foam condition. Put the attribute on the parameter of the private method that takes the value. "
                + "For a scope requirement, put it on the private method itself or on a '[Step]' record."
                + DiagnosticMessages.Docs("FOAM405"),
            issue.GetMessage());
        repaired.AssertValid();
        Assert.Empty(await repaired.AnalyzeAsync());
    }

    [Fact]
    public async Task Analyze_Should_ReportTheServiceLimit_When_TheCallbackHasNineParameters()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            namespace Shop;
            public sealed class Store;
            [Step] public sealed partial record AddKey
            {
                private IStep<int> Execute() => Read();
                private IStep<int> Read()
                    => Step((Store a, Store b, Store c, Store d, Store e, Store f, Store g, Store h, Store i) => 1);
            }
            """);

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var compilationErrors = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal(["CS1593"], compilationErrors.Select(static error => error.Id));
        Assert.Equal("FOAM231", Assert.Single(run.GeneratorDiagnostics).Id);
        var issue = Assert.Single(diagnostics);
        Assert.Equal("FOAM231", issue.Id);
        Assert.Equal(
            "The lambda of 'Step(...)' in 'Shop.AddKey.Read' takes 9 services. A private step can take at most 8. "
                + "Declare a '[Step]' record instead."
                + DiagnosticMessages.Docs("FOAM231"),
            issue.GetMessage());
    }
}
