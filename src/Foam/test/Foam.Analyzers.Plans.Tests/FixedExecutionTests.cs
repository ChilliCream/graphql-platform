using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public class FixedExecutionTests
{
    [Fact]
    public async Task Generate_Should_CompileWithWarningsAsErrors_When_AnEagerArgumentSuppressesNullability()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using static Foam.Flow;
            using static SExtensions;

            public static partial class S
            {
                [Step]
                internal readonly partial record struct Plus(int Value)
                {
                    private Result<int> Execute() => Ok(Value + 1);
                }

                [Step]
                internal readonly partial record struct LengthOf(string Text)
                {
                    private Result<int> Execute() => Ok(Text.Length);
                }
            }

            [Step]
            internal sealed partial record Root(int Start, string? Text)
            {
                private IStep<int> Execute()
                    => Plus(Start).Then(value => Plus(value).Then(LengthOf(Text!)));
            }
            """);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Fact]
    public async Task Generate_Should_CompileAndRun_When_AQueryProjectionSuppressesNullability()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using static Foam.Flow;
            using static SExtensions;

            public static partial class S
            {
                [Step]
                internal readonly partial record struct Plus(int Value)
                {
                    private Result<int> Execute() => Ok(Value + 1);
                }

                [Step]
                internal readonly partial record struct Maybe(string? Value)
                {
                    private Result<string?> Execute() => Ok(Value);
                }

                [Step]
                internal readonly partial record struct Text(string Value)
                {
                    private Result<int> Execute() => Ok(Value.Length);
                }
            }

            [Step]
            internal sealed partial record Root(int Start, string? Value)
            {
                private IStep<int> Execute()
                    => (from first in Plus(Start)
                        from second in Maybe(Value)
                        select second!).Then(selected => Text(selected));
            }
            """);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));
        var loadContext = new AssemblyLoadContext(nameof(FixedExecutionTests), isCollectible: true);

        try
        {
            // act
            var run = test.Run();
            using var image = new MemoryStream();
            var emission = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);

            // assert
            run.AssertValid();
            Assert.Empty(await run.AnalyzeAsync());
            Assert.Empty(emission.Diagnostics.Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
            image.Position = 0;
            var assembly = loadContext.LoadFromStream(image);
            var root = assembly.GetType("Root", throwOnError: true)!;
            var plan = (IStep<int>)Activator.CreateInstance(root, 10, "test")!;
            var result = await TestExecutor.ExecuteAsync(
                plan,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(4, result.Value);
        }
        finally
        {
            loadContext.Unload();
        }
    }
}
