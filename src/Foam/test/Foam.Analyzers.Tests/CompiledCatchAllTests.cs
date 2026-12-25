using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class CompiledCatchAllTests
{
    [Fact]
    public async Task RunAsync_Should_InvokeTheCompiledCatchAll_When_TheSourceFails()
    {
        // arrange
        var test = new CompilationTest("""
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Foam;

            namespace Consumer;

            [Step]
            internal sealed partial record Reject(List<string> Calls)
            {
                private Result<int> Execute()
                {
                    Calls.Add("source");
                    return Flow.Error("missing");
                }
            }

            [Step]
            internal sealed partial record ReturnValue(List<string> Calls)
            {
                private int Execute()
                {
                    Calls.Add("fallback");
                    return 42;
                }
            }

            [Step]
            internal sealed partial record CatchAll(List<string> Calls)
            {
                private IStep<int> Execute() => Steps.Reject(Calls).OrElse(Steps.ReturnValue(Calls));

                public static async Task<(bool Compiled, int Original, int Walked)> Probe(
                    List<string> originalCalls, List<string> walkedCalls)
                {
                    var original = await StepRuntime.Default.RunAsync(Plan, new CatchAll(originalCalls), default);
                    var walked = await StepRuntime.Default.RunAsync(
                        Plan.RewriteWithoutCompiledMethods(), new CatchAll(walkedCalls), default);
                    return (Plan.Root.HasCompiledMethod, original.Value, walked.Value);
                }
            }
            """);
        List<string> originalCalls = [], walkedCalls = [];

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        using var image = new MemoryStream();
        var emission = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emission.Success, string.Join(Environment.NewLine, emission.Diagnostics));
        image.Position = 0;
        var context = new AssemblyLoadContext(nameof(CompiledCatchAllTests), isCollectible: true);
        try
        {
            var type = context.LoadFromStream(image).GetType("Consumer.CatchAll", throwOnError: true)!;
            var probe = (Task<(bool Compiled, int Original, int Walked)>)type.GetMethod("Probe")!
                .Invoke(null, [originalCalls, walkedCalls])!;
            var (compiled, original, walked) = await probe;

            // assert
            var warning = Assert.Single(diagnostics);
            Assert.Equal("FOAM304", warning.Id);
            Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
            Assert.True(compiled);
            Assert.Equal(42, original);
            Assert.Equal(original, walked);
            Assert.Equal(["source", "fallback"], originalCalls);
            Assert.Equal(originalCalls, walkedCalls);
        }
        finally
        {
            context.Unload();
        }
    }
}
