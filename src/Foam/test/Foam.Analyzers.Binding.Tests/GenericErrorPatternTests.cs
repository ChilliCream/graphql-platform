using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class GenericErrorPatternTests
{
    private const string Imports = """
        using Foam;
        using static Foam.Flow;

        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrElse_Should_ReportTheUnmatchedError_When_AnInvariantArgumentDiffers(bool inPlan)
    {
        // arrange
        var test = new CompilationTest(
            Imports
                + """
                #pragma warning disable CS8509
                public interface IFault<T>;
                public sealed record Good : IFault<int>;
                public sealed record Bad : IFault<long>;
                [Step] public sealed partial record Fail(int Value)
                {
                    private Result<int> Execute() => Value == 0 ? Error(new Good()) : Error(new Bad());
                }
                """
                + Consumer(inPlan, "new Fail(Value)", "IFault<int> fault => Ok(70)"));

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        AssertMissing(diagnostics, "new Fail(Value)", "Bad");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrElse_Should_ReportTheUnmatchedError_When_TheInvariantArgumentIsFromAnotherAssembly(
        bool metadataOnly)
    {
        // arrange
        var shared = new CompilationTest(
            "namespace Shared; public interface IFault<T>; public sealed record Z;",
            "SharedTypes")
            .Run()
            .EmitReference(metadataOnly);
        var first = Library("First", "Good", "", shared, metadataOnly);
        var second = Library("Second", "Bad", "namespace Shared { internal sealed record Z; }", shared, metadataOnly);
        var test = new CompilationTest(
            Imports
                + "#pragma warning disable CS8509\n"
                + Consumer(
                    true,
                    "new First.Fail(Value).Then(value => new Second.Fail(value))",
                    "Shared.IFault<Shared.Z> fault => Ok(70)"),
            reference: shared);
        test.AddReference(first);
        test.AddReference(second);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        AssertMissing(diagnostics, "new First.Fail(Value).Then(value => new Second.Fail(value))", "Second.Bad");
    }

    [Theory]
    [InlineData("out", "string", "object", true, true)]
    [InlineData("in", "object", "string", true, true)]
    [InlineData("out", "string", "object", false, true)]
    [InlineData("out", "string", "object", true, false)]
    [InlineData("out", "string", "object", false, false)]
    public async Task OrElse_Should_ReportTheUnmatchedError_When_OnlyAVariantConversionCouldCoverIt(
        string variance,
        string actual,
        string pattern,
        bool inPlan,
        bool sealedError)
    {
        // arrange
        var test = new CompilationTest(
            Variant(variance, actual, sealedError)
                + Consumer(inPlan, "new Fail(Value)", $"IFault<{pattern}> fault => Ok(70)"));

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        AssertMissing(diagnostics, "new Fail(Value)", "Bad");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OrElse_Should_RunTheVariantArm_When_ThereIsADiscardFallback(bool sealedError)
    {
        // arrange
        var test = new CompilationTest(
            Variant("out", "string", sealedError)
                + Consumer(true, "new Fail(Value)", "IFault<object> fault => Ok(70), _ => error"),
            withImplementationOutput: true);
        var context = new AssemblyLoadContext(nameof(GenericErrorPatternTests), isCollectible: true);

        try
        {
            // act
            var run = test.Run();
            var diagnostics = await run.AnalyzeAsync();
            using var stream = new MemoryStream();
            var emitted = run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(emitted.Success);
            stream.Position = 0;
            var driver = context.LoadFromStream(stream).GetType("Run", throwOnError: true)!;
            var step = (IStep<int>)Activator.CreateInstance(driver, 1)!;
            var result = await new StepExecutor().ExecuteAsync(step, TestContext.Current.CancellationToken);

            // assert
            Assert.Empty(diagnostics);
            Assert.True(result.IsOk);
            Assert.Equal(70, result.Value);
        }
        finally
        {
            context.Unload();
        }
    }

    private static void AssertMissing(Diagnostic[] diagnostics, string source, string error)
    {
        var issue = Assert.Single(diagnostics);
        Assert.Equal("FOAM310", issue.Id);
        Assert.Equal(
            $"The switch in 'OrElse' has no arm for '{error}'. '{source}' can fail with '{error}'. "
                + "Add a last arm: '_ => error'. See https://chillicream.com/docs/foam/diagnostics/foam310 "
                + "or docs/diagnostics/foam310.md in the Foam package.",
            issue.GetMessage());
    }

    private static MetadataReference Library(
        string name,
        string error,
        string additionalType,
        MetadataReference reference,
        bool metadataOnly)
        => new CompilationTest(
            Imports
                + $$"""
                #pragma warning disable CS0436
                {{additionalType}}
                namespace {{name}}
                {
                    public sealed record {{error}} : Shared.IFault<Shared.Z>;
                    [Step] public sealed partial record Fail(int Value)
                    {
                        private Result<int> Execute() => Error(new {{error}}());
                    }
                }
                """,
            name,
            reference).Run().EmitReference(metadataOnly);

    private static string Variant(string variance, string argument, bool sealedError)
        => Imports
        + $$"""
            #pragma warning disable CS8509
            public interface IFault<{{variance}} T>;
            public {{(sealedError ? "sealed " : "")}}record Bad : IFault<{{argument}}>;
            [Step] public sealed partial record Fail(int Value)
            {
                private Result<int> Execute() => Error(new Bad());
            }
            """;

    private static string Consumer(bool inPlan, string source, string arms)
        => inPlan
            ? $$"""

                [Step] public sealed partial record Run(int Value)
                {
                    private IStep<int> Execute() => {{source}}.OrElse(error => error switch { {{arms}} });
                }
                """
            : $$"""

                public sealed record Run(int Value)
                {
                    public IStep<int> Execute() => {{source}}.OrElse(error => error switch { {{arms}} });
                }
                """;
}
