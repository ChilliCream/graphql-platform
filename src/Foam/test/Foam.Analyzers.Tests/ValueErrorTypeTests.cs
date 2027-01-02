using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class ValueErrorTypeTests
{
    [Fact]
    public async Task Report_Should_PointToExecuteReturnType_When_AValueAndErrorAreBothString()
    {
        var run = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;

            [Step]
            public partial record Normalize(string Input)
            {
                private Result<string> Execute() => Input.Length > 0 ? Ok(Input.Trim()) : Error("empty");
            }
            """).Run();

        var diagnostic = await AssertCollisionAsync(run, "Result<string>");
        Assert.StartsWith(
            "'Normalize' uses 'System.String' as its value and as an error. "
                + "A caller cannot tell a value from an error of the same type. "
                + "Give the error its own type, for example a record.",
            diagnostic.GetMessage(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Report_Should_PointToTheComposition_When_ItsCalleeContributesTheError()
    {
        var run = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            using static SExtensions;

            public static partial class S
            {
                [Step]
                public partial record Read
                {
                    private Result<int> Execute() => Error("missing");
                }
            }

            [Step]
            public partial record Format
            {
                private IStep<string> Execute() => from value in Read() select value.ToString();
            }
            """).Run();

        await AssertCollisionAsync(run, "IStep<string>");
    }

    [Theory]
    [InlineData("string", "string.Empty")]
    [InlineData("int", "0")]
    public async Task Report_Should_IgnoreNullability_When_ComparingTheValueToAnError(string type, string error)
    {
        var run = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;

            [Step]
            public partial record Read
            {
                private Result<{{type}}?> Execute() => Error({{error}});
            }
            """).Run();

        await AssertCollisionAsync(run, $"Result<{type}?>");
    }

    [Fact]
    public async Task Report_Should_TreatFailureAsAnErrorType_When_TheContractIsOpen()
    {
        var run = new CompilationTest(
            """
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;

            public sealed record Handwritten : IStep<Failure>
            {
                private static readonly Plan<Handwritten, Failure> s_plan = new(
                    PlanNode.LeafAsync<Handwritten, Failure>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<Failure> IStep<Failure>.Plan => s_plan;

                private ValueTask<Result<Failure>> Execute(StepContext context) => new(Ok(default(Failure)));
            }

            [Step]
            public partial record Read
            {
                private IStep<Failure> Execute() => new Handwritten();
            }
            """).Run();

        await AssertCollisionAsync(run, "IStep<Failure>");
    }

    [Fact]
    public async Task Report_Should_KeepThePlainResult_When_TheValueIsATypeParameter()
    {
        var run = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;

            using static SExtensions;

            public record Missing;

            public static partial class S
            {
                [Step]
                public partial record Check
                {
                    private Result<Unit> Execute() => Error(new Missing());
                }
            }

            [Step]
            public partial record Read<T>(IStep<T> Child)
            {
                private IStep<T> Execute() => Child.Do(Check());
            }
            """).Run();

        Assert.Empty(await run.AnalyzeAsync());
        run.AssertValid();
        Assert.Null(run.Output.GetTypeByMetadataName("Read`1+Result"));
        Assert.NotNull(run.Output.GetTypeByMetadataName("Read`1+Error"));
    }

    [Fact]
    public async Task Report_Should_KeepTheTypedResult_When_ValueAndErrorHaveDifferentTypes()
    {
        var run = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;

            public record Empty;

            [Step]
            public partial record Normalize(string Input)
            {
                private Result<string> Execute() => Input.Length > 0 ? Ok(Input.Trim()) : Error(new Empty());
            }
            """).Run();

        Assert.Empty(await run.AnalyzeAsync());
        run.AssertValid();
        Assert.NotNull(run.Output.GetTypeByMetadataName("Normalize+Result"));
    }

    private static async Task<Diagnostic> AssertCollisionAsync(RunResult run, string returnType)
    {
        var diagnostic = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal("FOAM311", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("Value type is also an error type", diagnostic.Descriptor.Title.ToString());
        var tree = Assert.Single(run.Input.SyntaxTrees);
        Assert.Equal(tree.FilePath, diagnostic.Location.GetLineSpan().Path);
        Assert.Equal(
            returnType,
            tree.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));
        return diagnostic;
    }
}
