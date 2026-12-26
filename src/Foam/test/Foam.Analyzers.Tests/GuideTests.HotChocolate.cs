namespace Foam.Analyzers.Tests;

public partial class GuideTests
{
    [Fact]
    public async Task HotChocolatePage_Should_CompileWithBothGenerators_When_UsingTheExampleSteps()
    {
        // arrange
        var folder = Path.Combine(FindFoamRoot(), "examples", "HotChocolate");
        var test = new CompilationTest(
            "global using System.Collections.Generic;",
            withHotChocolate: true,
            withImplementationOutput: true);
        test.Add(File.ReadAllText(Path.Combine(folder, "Usings.cs")), "Usings.cs");
        foreach (var file in Directory.EnumerateFiles(Path.Combine(folder, "Model"), "*.cs")
            .Concat(Directory.EnumerateFiles(Path.Combine(folder, "Steps"), "*.cs")))
        {
            // The guide supplies the composition and the resolvers that use it.
            if (Path.GetFileName(file) != "RenameProject.cs")
            {
                test.Add(File.ReadAllText(file), file);
            }
        }

        var examples = GuideExample.ReadAll(Read("hot-chocolate"));
        Assert.NotEmpty(examples);
        foreach (var example in examples)
        {
            test.Add(example.Code, $"Example{example.Line}.cs");
        }

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }
}
