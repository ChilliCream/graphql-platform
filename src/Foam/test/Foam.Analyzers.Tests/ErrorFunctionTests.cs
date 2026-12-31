namespace Foam.Analyzers.Tests;

public sealed class ErrorFunctionTests
{
    [Fact]
    public async Task Generate_Should_DeclareTheError_When_A_LeafHasANestedErrorType()
    {
        const string source = """
            using Foam;
            using static Foam.Flow;

            namespace App;

            public sealed record Missing(int Id);

            [Step]
            public sealed partial record Read(int Id)
            {
                private Result<int> Execute() => Id < 0 ? Error(new Missing(Id)) : Ok(Id);
            }
            """;

        var run = await RunAndAssertMissing(source);
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_DeclareTheError_When_A_CompositionFailsEarly()
    {
        const string source = """
            using Foam;
            using static Foam.Flow;

            namespace App;

            public sealed record Missing(int Id);

            [Step]
            public sealed partial record Read(int Id)
            {
                private IStep<int> Execute()
                    => Ok(Id).Then(value => value < 0 ? Error(new Missing(Id)) : Ok(value)).Map(value => value + 1);
            }
            """;

        var run = await RunAndAssertMissing(source);
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_DeclareTheError_When_A_CancellationHandlerReturnsError()
    {
        const string source = """
            using System.Threading;
            using Foam;
            using static Foam.Flow;

            namespace App;

            public sealed record Missing(int Id);

            [Step]
            public sealed partial record Read(int Id)
            {
                private IStep<int> Execute()
                    => Provide(Ok(Id), CancellationToken.None, () => Flow.Error(new Missing(Id)));
            }
            """;

        await RunAndAssertMissing(source);
    }

    [Fact]
    public async Task Generate_Should_NotDeclareAnError_When_TheLeafCallsAUserMethodNamedError()
    {
        const string source = """
            using Foam;
            using static Foam.Flow;

            namespace App;

            public sealed record Missing(int Id);

            [Step]
            public sealed partial record Read(int Id)
            {
                private Result<int> Execute() => Helpers.Error(new Missing(Id));
            }

            internal static class Helpers
            {
                public static Result<int> Error(Missing missing) => Ok(missing.Id);
            }
            """;

        var run = new CompilationTest(source).Run();
        var diagnostics = await run.AnalyzeAsync();

        run.AssertValid();
        Assert.Null(run.Output.GetTypeByMetadataName("App.Read+Error"));
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(Errors.UnexpectedOperation.Id, diagnostic.Id);
    }

    [Fact]
    public async Task Generate_Should_DeclareTheError_When_AFactoryArgumentDelaysFlowErrorBinding()
    {
        var run = RunWithGeneratedFactoryArgument("Error<Missing>");

        run.AssertValid();
        Assert.Equal(["App.Missing"], DeclaredErrors(run));
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Fact]
    public async Task Generate_Should_NotDeclareAnError_When_AFactoryArgumentDelaysUserErrorBinding()
    {
        var run = RunWithGeneratedFactoryArgument("Helpers.Error<Missing>");

        run.AssertValid();
        Assert.Null(run.Output.GetTypeByMetadataName("App.Read+Error"));
        var diagnostic = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal(Errors.UnexpectedOperation.Id, diagnostic.Id);
    }

    // The explicit Missing type argument is known before the generated Lookup factory can bind.
    private static RunResult RunWithGeneratedFactoryArgument(string errorMethod)
        => new CompilationTest(
            $$"""
            using Foam;
            using static App.SExtensions;
            using static Foam.Flow;

            namespace App;

            public sealed record Missing(int Id);

            public static partial class S
            {
                [Step]
                public sealed partial record Lookup(int Id)
                {
                    public Missing Problem => new(Id);

                    private Result<int> Execute() => Ok(Id);
                }
            }

            [Step]
            public sealed partial record Read(int Id)
            {
                private Result<int> Execute() => {{errorMethod}}(Lookup(Id).Problem);
            }

            internal static class Helpers
            {
                public static Result<int> Error<T>(T problem) => Ok(0);
            }
            """).Run();

    private static async Task<RunResult> RunAndAssertMissing(string source)
    {
        var run = new CompilationTest(source).Run();

        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(["App.Missing"], DeclaredErrors(run));
        return run;
    }

    private static string[] DeclaredErrors(RunResult run)
    {
        var error = run.Output.GetTypeByMetadataName("App.Read+Error");
        Assert.NotNull(error);
        return error
            .GetUnionCaseFactories()
            .SelectMany(c => c.Parameters)
            .Select(p => p.Type.ToDisplayString())
            .ToArray();
    }
}
