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

    public static async Task AssertSameAsync<T>(Compilation output, string stepName, params object?[] inputs)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var image = new MemoryStream();
        Assert.True(output.Emit(image, cancellationToken: cancellationToken).Success);
        image.Position = 0;
        var loadContext = new AssemblyLoadContext(nameof(AuthoredResult), isCollectible: true);
        try
        {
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
