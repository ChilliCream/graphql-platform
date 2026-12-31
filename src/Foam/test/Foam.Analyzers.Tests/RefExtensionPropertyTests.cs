using Foam.Analyzers.Analysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public class RefExtensionPropertyTests
{
    [Theory]
    [InlineData("using Extensions;", true)]
    [InlineData("global using Extensions;", true)]
    [InlineData("using static Extensions.Reads;", true)]
    [InlineData("using Alias = Extensions.Reads;", false)]
    [InlineData("", false)]
    public void InScope_Should_IndexOnlyPossibleRefReads_When_MetadataExtensionsAreImported(string imports, bool visible)
    {
        // arrange
        var library = new CompilationTest("""
            namespace Extensions;
            public static class Reads
            {
                extension(ref int value)
                {
                    public int Bumped => ++value;
                    public int this[int index] => value += index;
                }
                extension(int value)
                {
                    public int Read => value;
                }
            }
            """, "Extensions").Run().EmitReference(metadataOnly: true);
        var test = new CompilationTest("namespace App; public class Container { public int Read() => 0; }", reference: library);
        if (imports.StartsWith("global ", StringComparison.Ordinal))
        {
            test.Add(imports, "Imports.cs");
        }
        else
        {
            test.Replace("Steps.cs", imports + " namespace App; public class Container { public int Read() => 0; }");
        }
        var tree = test.Compilation.SyntaxTrees.First();
        var token = TestContext.Current.CancellationToken;
        var method = tree.GetRoot(token).DescendantNodes().OfType<MethodDeclarationSyntax>().Single();

        // act
        var names = RefExtensionNames.InScope(test.Compilation.GetSemanticModel(tree), method, token);

        // assert
        Assert.Equal(visible, names.Contains("Bumped"));
        Assert.Equal(visible, names.Contains(VariableUse.Indexer));
        Assert.DoesNotContain("Read", names);
        Assert.DoesNotContain("Length", names);
    }

    [Theory]
    [InlineData("value.Bumped", "public int Bumped => ++value;")]
    [InlineData("value[1]", "public int this[int index] => value += index;")]
    public void Generate_Should_RejectNewRefExtensionReads_When_AnotherFileChanges(string read, string member)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            namespace App;
            public static partial class S
            {
                [Step] public partial record Number(int Value) { private int Execute() => Value; }
            }
            [Step] public partial record Composition
            {
                private IStep<int> Execute() => S.Number(3).Then(value => S.Number({{read}}));
            }
            """);
        const string path = "Reads.cs";
        test.Add($$"""
            namespace App;
            public static class Reads { extension(int value) { {{member.Replace("++", "", StringComparison.Ordinal).Replace("+=", "+", StringComparison.Ordinal)}} } }
            """, path);
        var before = test.Run();

        // act
        test.Replace(path, $$"""
            namespace App;
            public static class Reads { extension(ref int value) { {{member}} } }
            """);
        var after = test.Run();

        // assert
        before.AssertValid();
        Assert.Contains(after.GeneratorDiagnostics, diagnostic => diagnostic.Id == "FOAM201"
            && diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan) == read);
    }
}
