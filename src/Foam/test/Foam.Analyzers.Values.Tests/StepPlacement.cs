using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Runs a composition with its steps in the same project or in a referenced one. C# knows the factory and the interface
/// of a step before the generator runs only when the step is referenced.
/// </summary>
internal static class StepPlacement
{
    public static (RunResult Run, byte[]? Library) Run(string steps, string composition, bool isReferenced)
    {
        if (!isReferenced)
        {
            var local = Create(steps);
            local.Add(composition, "Composition.cs");
            return (local.Run(allowAuthoredErrors: true), null);
        }

        var library = Create(steps, "Library").Run();
        library.AssertValid();
        using var image = new MemoryStream();
        Assert.True(library.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        var test = Create(composition);
        test.AddReference(MetadataReference.CreateFromImage(image.ToArray()));
        return (test.Run(allowAuthoredErrors: true), image.ToArray());
    }

    public static async Task AssertSameAsync<T>(
        string steps,
        string composition,
        bool isReferenced,
        string stepName,
        params object?[] inputs)
    {
        var (run, library) = Run(steps, composition, isReferenced);
        run.AssertValid();
        foreach (var input in inputs)
        {
            await AuthoredResult.AssertSameAsync<T>(run.Output, library, stepName, input);
        }
    }

    private static CompilationTest Create(string source, string name = "Consumer")
    {
        var test = new CompilationTest(source, name);
        foreach (
            var type in new[]
            {
                typeof(System.Runtime.CompilerServices.DynamicAttribute),
                typeof(Microsoft.CSharp.RuntimeBinder.Binder)
            })
        {
            test.AddReference(MetadataReference.CreateFromFile(type.Assembly.Location));
        }
        return test;
    }
}
