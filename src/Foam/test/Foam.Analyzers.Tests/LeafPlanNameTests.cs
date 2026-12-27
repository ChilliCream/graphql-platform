using Foam.Analyzers.Filters;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public class LeafPlanNameTests
{
    [Fact]
    public void Generate_Should_RejectReservedName_When_TheStepDeclaresAPlanProperty()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;

            [Step]
            public sealed partial record Leaf
            {
                public int Plan => 42;

                private Result<int> Execute() => Flow.Ok(Plan);
            }
            """);

        // act
        var run = test.Run();

        // assert
        AssertReservedPlan(run, "Steps.cs", "Plan", "Leaf");
    }

    [Fact]
    public void Generate_Should_RejectReservedName_When_TheStepDeclaresAPlanMethodInAnotherPart()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;

            [Step]
            public readonly partial record struct Leaf
            {
                private Result<int> Execute() => Flow.Ok(Plan());
            }
            """);
        test.Add("public readonly partial record struct Leaf { private int Plan() => 42; }", "Members.cs");

        // act
        var run = test.Run();

        // assert
        AssertReservedPlan(run, "Members.cs", "Plan", "Leaf");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_Should_RejectReservedName_When_TheStepInheritsAnAuthoredPlan(bool metadata)
    {
        // arrange
        const string parent = "public record Parent { protected int Plan => 42; }";
        var test = new CompilationTest("""
            using Foam;

            [Step]
            public sealed partial record Leaf : Parent
            {
                private Result<int> Execute() => Flow.Ok(42);
            }
            """);
        if (metadata)
        {
            test.AddReference(new CompilationTest(parent, "Producer").Run().EmitReference(metadataOnly: true));
        }
        else
        {
            test.Add(parent, "Parent.cs");
            test.Replace("Parent.cs", "public record Parent;");
            test.Run().AssertValid();
        }

        // act
        if (!metadata)
        {
            test.Replace("Parent.cs", parent);
        }
        var run = test.Run();

        // assert
        if (metadata)
        {
            AssertReservedPlan(run, "Steps.cs", "Leaf", "Leaf");
        }
        else
        {
            AssertReservedPlan(run, "Parent.cs", "Plan", "Leaf");
            Assert.Equal(Assert.Single(test.RunFresh().GeneratorDiagnostics).ToString(),
                Assert.Single(run.GeneratorDiagnostics).ToString());
        }
    }

    [Fact]
    public void Inspect_Should_InvalidateBothSteps_When_SeparateBaseFilesChange()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;

            [Step] public sealed partial record First : FirstBase
            {
                private Result<int> Execute() => Flow.Ok(1);
            }

            [Step] public sealed partial record Second : SecondBase
            {
                private Result<int> Execute() => Flow.Ok(2);
            }
            """);
        test.Add("public record FirstBase;", "FirstBase.cs");
        test.Add("public record SecondBase;", "SecondBase.cs");
        var cache = new DeclarationSurface(test.Compilation).CreateInspectionCache();
        Assert.All(cache.Inspect(test.Compilation, TestContext.Current.CancellationToken), static result => Assert.Empty(result.Diagnostics));

        // act
        test.Replace("FirstBase.cs", "public record FirstBase { protected int Plan => 1; }");
        var firstEdit = cache.Inspect(test.Compilation, TestContext.Current.CancellationToken);
        test.Replace("SecondBase.cs", "public record SecondBase { protected int Plan => 2; }");
        var secondEdit = cache.Inspect(test.Compilation, TestContext.Current.CancellationToken);

        // assert
        AssertReservedName(Assert.Single(firstEdit.SelectMany(static result => result.Diagnostics)), "First");
        Assert.Collection(secondEdit.SelectMany(static result => result.Diagnostics),
            first => AssertReservedName(first, "First"),
            second => AssertReservedName(second, "Second"));
        var fresh = new DeclarationSurface(test.Compilation).CreateInspectionCache().Inspect(test.Compilation, TestContext.Current.CancellationToken);
        Assert.Equal(fresh.AsEnumerable(), secondEdit.AsEnumerable());

        static void AssertReservedName(Models.DiagnosticInfo diagnostic, string name)
        {
            Assert.Equal("FOAM107", diagnostic.DescriptorId);
            Assert.Equal($"global::{name}", diagnostic.Properties.ToRoslyn(diagnostic.DescriptorId)["foam.step"]);
        }
    }

    [Fact]
    public void Generate_Should_ExposeTheLeafPlan_When_TheReceiverHasItsOwnPlan()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;

            namespace Requests;

            public static class Other
            {
                public const int Plan = 42;
            }

            [Step]
            public sealed partial record Leaf
            {
                private Result<int> Execute() => Flow.Ok(Other.Plan);
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(Accessibility.Public,
            run.Output.GetTypeByMetadataName("Requests.Leaf")!.GetMembers("Plan").SingleOrDefault()?.DeclaredAccessibility);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_Should_ExposeTheDerivedPlan_When_TheBaseAlsoGeneratesAPlan(bool metadata)
    {
        // arrange
        const string parent = """
            using Foam;

            [Step]
            public partial record Parent
            {
                private Result<int> Execute() => Flow.Ok(42);
            }
            """;
        var test = new CompilationTest("""
            using Foam;

            [Step]
            public sealed partial record Leaf : Parent
            {
                private Result<string> Execute() => Flow.Ok("child");
            }
            """);
        const string leafSource = "Foam.Leaf.Leaf";
        string? before = null;
        if (metadata)
        {
            test.AddReference(new CompilationTest(parent, "Producer").Run().EmitReference(metadataOnly: true));
        }
        else
        {
            test.Add(parent.Replace("[Step]\n", "", StringComparison.Ordinal), "Parent.cs");
            var initial = test.Run();
            initial.AssertValid();
            before = initial.GetSource(leafSource);
        }

        // act
        if (!metadata)
        {
            test.Replace("Parent.cs", parent);
        }
        var run = test.Run();

        // assert
        run.AssertValid();
        var leaf = run.Output.GetTypeByMetadataName("Leaf")!;
        var plan = Assert.IsType<IPropertySymbol>(Assert.Single(leaf.GetMembers("Plan")), exactMatch: false);
        Assert.Equal("Foam.Plan<Leaf, string>", plan.Type.ToDisplayString());
        if (!metadata)
        {
            var edited = run.GetSource(leafSource);
            Assert.NotEqual(before, edited);
            Assert.Equal(test.RunFresh().GetSource(leafSource), edited);
        }
    }

    [Theory]
    [InlineData("Plan")]
    [InlineData("Leaf<Plan>")]
    public void Generate_Should_RejectTheShape_When_ATypeOrTypeParameterIsNamedPlan(string declaration)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;

            [Step]
            public partial record {{declaration}}
            {
                private Result<int> Execute() => Flow.Ok(42);
            }
            """);

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM107", diagnostic.Id);
        Assert.Contains("Foam reserves 'Plan' on this step", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.Empty(run.Result.GeneratedSources);
    }

    [Theory]
    [InlineData("public static int Plan() => 42;")]
    [InlineData("public static int Plan => 42;")]
    public async Task Generate_Should_KeepTheGeneratedMember_When_AnExtensionIsNamedPlan(string member)
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;

            [Step]
            public sealed partial record Leaf
            {
                private Result<int> Execute() => Flow.Ok(42);

                public static Plan<Leaf, int> Inspect() => Leaf.Plan;
            }
            """);
        test.Add($$"""
            public static class LeafExtensions
            {
                extension (Leaf)
                {
                    {{member}}
                }
            }
            """, "Extension.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    private static void AssertReservedPlan(RunResult run, string path, string identifier, string stepName)
    {
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM107", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(path, diagnostic.Location.GetLineSpan().Path);
        var tree = run.Input.SyntaxTrees.Single(tree => tree.FilePath == path);
        Assert.Equal(identifier, tree.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));
        Assert.StartsWith($"'{stepName}' declares reserved member 'Plan'.", diagnostic.GetMessage());
        Assert.Empty(run.Result.GeneratedSources);
    }
}
