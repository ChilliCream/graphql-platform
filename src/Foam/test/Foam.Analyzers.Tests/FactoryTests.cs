using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public class FactoryTests
{
    [Fact]
    public async Task Generate_Should_PreserveDefaults_When_InputsHaveLiteralValues()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            namespace @event;

            public enum Level : byte { Default = 2 }

            public static partial class Catalog
            {
                [Step]
                public readonly partial record struct Read(
                    string @Class = "line\nbreak",
                    int Id = -5,
                    float Ratio = 1.25f,
                    decimal Price = 0.01m,
                    double Empty = double.NaN,
                    float High = float.PositiveInfinity,
                    string? Description = null,
                    Level Setting = Level.Default)
                {
                    private Result<int> Execute() => Ok(Id);
                }
            }

            [Step] public partial record Request { private IStep<int> Execute() => Catalog.Read(); }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var factories = run.Output.GetTypeByMetadataName("event.CatalogExtensions")!;
        var method = Assert.IsType<IMethodSymbol>(Assert.Single(factories.GetMembers("Read")), exactMatch: false);
        Assert.Equal(
            ["class", "id", "ratio", "price", "empty", "high", "description", "setting"],
            method.Parameters.Select(p => p.Name));
        Assert.Equal(new object?[] { "line\nbreak", -5, 1.25f, 0.01m, double.NaN, float.PositiveInfinity, null, (byte)2 },
            method.Parameters.Select(p => p.ExplicitDefaultValue));
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Task")]
    [InlineData("ValueTask")]
    public async Task Generate_Should_InjectServicesAndCancellation_When_TheLeafIsAsync(string taskType)
    {
        // arrange
        var test = new CompilationTest($$"""
            using System.Threading;
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;

            public record Missing(int Id);

            public interface ICatalog
            {
                Task<string?> FindAsync(int id, CancellationToken cancellationToken);
            }

            [Step]
            public sealed partial record Find(int Id)
            {
                private async {{taskType}}<Result<string>> Execute(ICatalog catalog, CancellationToken cancellationToken)
                {
                    var name = await catalog.FindAsync(Id, cancellationToken);
                    return name is null ? Error(new Missing(Id)) : Ok(name);
                }
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        await run.GetSnapshot(taskType).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_InferErrors_When_MappingAnExternalResult()
    {
        // arrange
        var test = new CompilationTest("""
            using System.Threading.Tasks;
            using Foam;

            public record Missing;
            public record Unavailable;

            public interface ICatalog
            {
                ValueTask<Result<string>> ReadAsync(int id, StepContext context);
            }

            public static partial class S
            {
                [Step]
                public readonly partial record struct Read(int Id)
                {
                    private async ValueTask<Result<string>> Execute(ICatalog catalog, StepContext context)
                    {
                        var result = await catalog.ReadAsync(Id, context);
                        if (result.IsOk)
                        {
                            return Flow.Ok(result.Value);
                        }
                        return result.Error.Value switch
                        {
                            Missing missing => Flow.Error(missing),
                            Unavailable unavailable => Flow.Error(unavailable),
                            _ => throw new System.InvalidOperationException()
                        };
                    }
                }
            }

            [Step]
            public sealed partial record Lookup(int Id)
            {
                private IStep<string> Execute() => S.Read(Id);
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        var error = run.Output.GetTypeByMetadataName("Lookup+Error")!;
        Assert.Equal(["Missing", "Unavailable"],
            error.GetUnionCaseFactories().SelectMany(c => c.Parameters).Select(p => p.Type.Name).Order());
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("MissingName", "[Step] public partial record (int Id) { private Result<int> Execute() => Ok(Id); }")]
    [InlineData("MissingParameter", "[Step] public partial record First(int ) { private Result<int> Execute() => Ok(1); }")]
    [InlineData("UnfinishedCall", "[Step] public partial record Read(int Id) { private IStep<int> Execute() => Unknown(; }")]
    [InlineData("InvalidReturn", "[Step] public partial record Read { private Task<Task<int[]>> Execute() => null!; }")]
    [InlineData("IncompleteLambda", "[Step] public partial record Read { private IStep<int> Execute() => Ok(1).Then(x => ); }")]
    public async Task Inspect_Should_RemainResponsive_When_CodeIsIncomplete(string caseName, string fragment)
    {
        // arrange
        var test = new CompilationTest($$"""
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;

            {{fragment}}
            """);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        await run.GetSnapshot(caseName, diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }
}
