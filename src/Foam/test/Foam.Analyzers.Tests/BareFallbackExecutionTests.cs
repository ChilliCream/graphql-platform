using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public class BareFallbackExecutionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_ConstructBothOperandsBeforePrimaryExecution_When_UsingABareFallback(
        bool throwDuringConstruction)
    {
        // arrange
        var constructionFault = throwDuringConstruction
            ? new InvalidOperationException("Fallback construction failed.")
            : null;
        var test = new CompilationTest(
            """
            using System;
            using System.Collections.Generic;
            using Foam;

            namespace Consumer;

            public static partial class S
            {
                [Step]
                internal readonly partial record struct Read(
                    List<string> Calls, string Name, int Value, Exception? ConstructionFault)
                {
                    private readonly int _value = Build(Calls, Name, Value, ConstructionFault);

                    private Result<int> Execute()
                    {
                        Calls.Add($"run {Name}");
                        return Flow.Ok(_value);
                    }

                    private static int Build(List<string> calls, string name, int value, Exception? fault)
                    {
                        calls.Add($"build {name}");
                        if (fault is not null)
                        {
                            throw fault;
                        }

                        return value;
                    }
                }
            }

            [Step]
            internal sealed partial record Fallback(List<string> Calls, Exception? ConstructionFault)
            {
                private IStep<int> Execute()
                    => S.Read(Calls, "primary", 4, null)
                        .OrElse(S.Read(Calls, "fallback", 7, ConstructionFault));
            }
            """);
        string[] expectedCalls = throwDuringConstruction
            ? ["build primary", "build fallback"]
            : ["build primary", "build fallback", "run primary"];
        int? expectedValue = throwDuringConstruction ? null : 4;

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        using var image = new MemoryStream();
        var emission = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        if (!emission.Success)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, emission.Diagnostics));
        }

        image.Position = 0;
        var (calls, value, exception) = await RunAsync(image, constructionFault);

        // assert
        Assert.Empty(emission.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));
        Assert.Equal(
            [
                (
                    "FOAM309",
                    DiagnosticSeverity.Warning,
                    "'OrElse' handles the errors of a step that has none. "
                        + "'S.Read(Calls, \"primary\", 4, null)' cannot fail. Remove the 'OrElse' call."
                        + DiagnosticMessages.Docs("FOAM309"))
            ],
            diagnostics.Select(d => (d.Id, d.Severity, d.GetMessage())));
        Assert.Equal(expectedCalls, calls);
        Assert.Equal(expectedValue, value);
        Assert.Same(constructionFault, exception);
    }

    private static async Task<(List<string> Calls, int? Value, Exception? Exception)> RunAsync(
        Stream image,
        InvalidOperationException? constructionFault)
    {
        var loadContext = new AssemblyLoadContext(nameof(BareFallbackExecutionTests), isCollectible: true);
        try
        {
            var assembly = loadContext.LoadFromStream(image);
            var root = assembly.GetType("Consumer.Fallback", throwOnError: true)!;
            var calls = new List<string>();
            var plan = (IStep<int>)Activator.CreateInstance(root, calls, constructionFault)!;
            int? value = null;
            var exception = await Record.ExceptionAsync(async () =>
            {
                var result = await TestExecutor.ExecuteAsync(
                    plan,
                    cancellationToken: TestContext.Current.CancellationToken);
                value = result.Value;
            });
            return (calls, value, exception);
        }
        finally
        {
            loadContext.Unload();
        }
    }
}
