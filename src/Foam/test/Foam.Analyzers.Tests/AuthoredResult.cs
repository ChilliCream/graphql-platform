using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Compares a composition with plain C#: the authored Execute, the compiled plan and the walked plan must give the same
/// value or the same error.
/// </summary>
internal static class AuthoredResult
{
    public static async Task AssertSameAsync<T>(string source, string stepName)
    {
        var run = new CompilationTest(source).Run();
        run.AssertValid();
        await AssertSameAsync<T>(run.Output, stepName, 5);
    }

    public static Task AssertSameAsync<T>(Compilation output, string stepName, params object?[] inputs)
        => AssertSameAsync<T>(output, library: null, stepName, inputs);

    // The library is the image of the project that the compilation references.
    public static async Task AssertSameAsync<T>(
        Compilation output,
        byte[]? library,
        string stepName,
        params object?[] inputs)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var image = new MemoryStream();
        Assert.True(output.Emit(image, cancellationToken: cancellationToken).Success);
        image.Position = 0;
        var loadContext = new AssemblyLoadContext(nameof(AuthoredResult), isCollectible: true);
        try
        {
            if (library is not null)
            {
                loadContext.LoadFromStream(new MemoryStream(library));
            }

            var stepType = loadContext.LoadFromStream(image).GetType(stepName, throwOnError: true)!;
            var step = (IStep<T>)Activator.CreateInstance(stepType, inputs)!;
            var execute = stepType.GetMethod("Execute", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var authored = (IStep<T>)execute.Invoke(step, null)!;
            var expected = Read(await TestExecutor.ExecuteAsync(authored, cancellationToken: cancellationToken));
            var assertPlan = typeof(AuthoredResult)
                .GetMethod(nameof(AssertPlanAsync), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(stepType, typeof(T));
            await (Task)assertPlan.Invoke(null, [step, expected])!;
        }
        finally
        {
            loadContext.Unload();
        }
    }

    /// <summary>
    /// Asserts that the generator reports the write of a value of the plan in code that is valid C#.
    /// </summary>
    public static void AssertWrite(string source, string site)
    {
        // act
        var run = new CompilationTest(source).Run(true);

        // assert
        var token = TestContext.Current.CancellationToken;
        var error = Assert.Single(
            run.GeneratorDiagnostics,
            static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var authored = error.Location.SourceTree!;
        Assert.Equal(("FOAM201", site), (error.Id, authored.GetText(token).ToString(error.Location.SourceSpan)));
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(token),
            diagnostic =>
                diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Location.SourceTree == authored);
    }

    private static async Task AssertPlanAsync<TRoot, T>(TRoot step, object? expected) where TRoot : IStep<T>
    {
        var plan = (Plan<TRoot, T>)typeof(TRoot).GetProperty("Plan")!.GetValue(null)!;
        var context = StepRuntime.Default.CreateContext(cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.Equal(expected, Read(await context.Runtime.RunAsync(plan, step, context)));
        Assert.Equal(
            expected,
            Read(await context.Runtime.RunAsync(plan.RewriteWithoutCompiledMethods(), step, context)));
    }

    private static object? Read<T>(Result<T> result) => result.IsOk ? result.Value : result.Error.Value;
}
