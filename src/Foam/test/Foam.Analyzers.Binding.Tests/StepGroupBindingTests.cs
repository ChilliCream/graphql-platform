using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class StepGroupBindingTests
{
    private const string Group = """
        using Foam;
        namespace Shop;
        public sealed record Missing;
        public static partial class Clients
        {
            public static partial class Write
            {
                [Step] public sealed partial record Delete(int Id)
                {
                    private Result<int> Execute() => Id < 0 ? Flow.Error(new Missing()) : Flow.Ok(Id + 1);
                }
                [Step] public sealed partial record Forward<T>(IStep<T> Next)
                {
                    private IStep<T> Execute() => Next;
                }
            }
        }
        """;

    private const string GenericHold =
        "[Step] public sealed partial record Hold<T>(T Value) { private T Execute() => Value; }";

    [Theory]
    [InlineData("using Shop;", "Clients.Write.Delete(1)", 2)]
    [InlineData("using Shop;", "Shop.Clients.Write.Delete(1)", 2)]
    [InlineData("using Shop;", "global::Shop.Clients.Write.Delete(1)", 2)]
    [InlineData("using Shop; using Edit = Shop.Clients.Write;", "Edit.Delete(1)", 2)]
    [InlineData("using Shop; using S = Shop;", "S.Clients.Write.Delete(1)", 2)]
    [InlineData("using static Shop.Clients_WriteExtensions;", "Delete(1)", 2)]
    [InlineData("global using static Shop.Clients_WriteExtensions;", "Delete(1)", 2)]
    [InlineData("using Shop;", "Clients.Write.Forward(Clients.Write.Delete(1))", 2)]
    [InlineData("using static Shop.Clients_WriteExtensions;", "Forward(Delete(1))", 2)]
    [InlineData("using Shop;", "Clients.Write.Delete(1).Forward()", 2)]
    [InlineData("using static Shop.Clients_WriteExtensions;", "Delete(1).Then(Delete)", 3)]
    [InlineData("using Shop;", "from x in Clients.Write.Delete(1) from y in Clients.Write.Delete(x) select y", 3)]
    public async Task Link_Should_RunAndExposeTheError_When_ACompositionCallsAGroupedFactory(
        string imports,
        string expression,
        int value)
    {
        // arrange
        var test = Create(imports, expression);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var error = run.Output.GetTypeByMetadataName("App.Change+Error");
        Assert.Equal(["Shop.Missing"], ReadErrorTypes(error));
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(value, await RunAsync(run));
    }

    [Theory]
    [InlineData("Steps", "F.Hold(Id).Then(x => F.Hold(x))", 3)]
    [InlineData("Clients", "F.Hold(Id).Then(x => F.Hold(x))", 3)]
    [InlineData("Steps", "F.Hold(Id + 1).Then(x => F.Hold(x))", 4)]
    [InlineData("Clients.Write", "F.Hold(Id + 1).Then(x => F.Hold(x))", 4)]
    [InlineData("Steps", "F.Hold((Left: 2, Right: 3)).Then(x => F.Hold(x)).Map(x => x.Left + x.Right)", 5)]
    [InlineData("Clients", "F.Hold((Left: 2, Right: 3)).Then(x => F.Hold(x)).Map(x => x.Left + x.Right)", 5)]
    [InlineData("Steps", "F.Hold((int?)null).Then(x => F.Hold(x)).Map(x => x ?? 6)", 6)]
    [InlineData("Clients", "F.Hold((int?)null).Then(x => F.Hold(x)).Map(x => x ?? 6)", 6)]
    [InlineData("Steps", "from x in F.Hold(3) let next = x + 4 from y in F.Hold(next) select y", 7)]
    [InlineData("Clients", "from x in F.Hold(3) let next = x + 4 from y in F.Hold(next) select y", 7)]
    [InlineData("Steps", "from x in F.Hold(3) from y in F.Hold(x + 5) select y", 8)]
    [InlineData("Clients", "from x in F.Hold(3) from y in F.Hold(x + 5) select y", 8)]
    public async Task Link_Should_RunTheSecondGenericStep_When_ItsArgumentComesFromAnotherGenericStep(
        string factory,
        string expression,
        int expected)
    {
        // arrange
        var qualifier = factory == "Steps" ? "Shop.Steps" : factory;
        var test = Create("using Shop;", expression.Replace("F.", qualifier + ".", StringComparison.Ordinal), id: 3);
        var steps = factory switch
        {
            "Clients" => $"public static partial class Clients {{ {GenericHold} }}",
            "Clients.Write" =>
                $"public static partial class Clients {{ public static partial class Write {{ {GenericHold} }} }}",
            _ => GenericHold
        };
        test.Replace("Group.cs", "using Foam; namespace Shop; " + steps);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(expected, await RunAsync(run));
    }

    [Fact]
    public void Link_Should_BindTheTypeAndTheFactory_When_TheirNamesAreTheSame()
    {
        // arrange
        var test = Create("using Shop;", "Clients.Write.Delete(1)");
        test.Add(
            """
            using Shop;
            public static class Probe
            {
                public static object Create() => new Clients.Write.Delete(1);
                public static object Call() => Clients.Write.Delete(1);
            }
            """,
            "Probe.cs");

        // act
        var run = test.Run();
        var tree = run.Output.SyntaxTrees.Single(static tree => tree.FilePath == "Probe.cs");
        var model = run.Output.GetSemanticModel(tree);
        var root = tree.GetRoot(TestContext.Current.CancellationToken);
        var creation = root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Single();
        var call = root.DescendantNodes().OfType<InvocationExpressionSyntax>().Single();

        // assert
        run.AssertValid();
        var cancellationToken = TestContext.Current.CancellationToken;
        var constructor =
            Assert.IsType<IMethodSymbol>(model.GetSymbolInfo(creation, cancellationToken).Symbol, exactMatch: false);
        var factory =
            Assert.IsType<IMethodSymbol>(model.GetSymbolInfo(call, cancellationToken).Symbol, exactMatch: false);
        Assert.Equal(MethodKind.Constructor, constructor.MethodKind);
        Assert.Equal("Shop.Clients.Write.Delete", factory.ReturnType.ToDisplayString());
        Assert.Equal("Clients_WriteExtensions", factory.ContainingType.ContainingType?.Name);
    }

    [Fact]
    public void Link_Should_ReportFOAM202_When_TwoImportedGroupsOfferTheSameFactory()
    {
        // arrange
        var test = Create(
            "using static Shop.Clients_WriteExtensions; using static Other.Clients_WriteExtensions;",
            "Delete(1)");
        test.Add(Group.Replace("namespace Shop;", "namespace Other;", StringComparison.Ordinal), "Other.cs");

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM202", issue.Id);
        var fixes = issue.GetMessage().Split('\'').Where(text => text.StartsWith("global::", StringComparison.Ordinal));
        Assert.Collection(
            fixes,
            other => Assert.Equal("global::Other.Clients.Write.Delete(1)", other),
            shop => Assert.Equal("global::Shop.Clients.Write.Delete(1)", shop));
        var source = run.Input.SyntaxTrees.Single(tree => tree.FilePath == "Steps.cs").ToString();
        foreach (var fix in fixes)
        {
            test.Replace("Steps.cs", source.Replace("=> Delete(1)", $"=> {fix}", StringComparison.Ordinal));
            test.Run().AssertValid();
        }
    }

    [Fact]
    public async Task Link_Should_UseTheFactorySelectedByCSharp_When_TwoGroupsOfferTheSameName()
    {
        // arrange
        var test = Create(
            "using static Shop.Clients_WriteExtensions; using static Other.Clients_WriteExtensions;",
            "Delete(1)");
        test.Add(
            """
            using Foam;
            namespace Other;
            public static partial class Clients
            {
                public static partial class Write
                {
                    [Step] public sealed partial record Delete(string Id)
                    {
                        private int Execute() => Id.Length;
                    }
                }
            }
            """,
            "Other.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(2, await RunAsync(run));
    }

    [Theory]
    [InlineData("Clients.Write.Delete")]
    [InlineData("Clients.Write.Hold<int>")]
    public async Task Link_Should_LeaveTheQualifiedMethodGroupToTheCompiler_When_TheMemberIsAType(string operand)
    {
        // arrange
        var test = Create("using Shop;", $"Clients.Write.Delete(1).Then({operand})");
        AddHold(test, GenericHold, nested: true);

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(
            ["CS0119"],
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity == DiagnosticSeverity.Error)
                .Select(static issue => issue.Id));
    }

    [Fact]
    public async Task Link_Should_ReportFOAM206_When_AnImportedMethodGroupNeedsATypeArgument()
    {
        // arrange
        var test = Create("using static Shop.Clients_WriteExtensions;", "Delete(1).Then(Hold)");
        AddHold(test, GenericHold, nested: true);

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Equal(["FOAM206"], (await run.AnalyzeAsync()).Select(static issue => issue.Id));
    }

    [Theory]
    [InlineData("Clients", "Then", "Clients.Hold")]
    [InlineData("Clients", "Do", "Clients.Hold")]
    [InlineData("Clients.Write", "Then", "Clients.Write.Hold")]
    [InlineData("Clients.Write", "Do", "Clients.Write.Hold")]
    [InlineData("Clients.Write", "Then<int, int>", "Clients.Write.Hold")]
    [InlineData("Clients.Write", "Then", "Edit.Hold")]
    public async Task Link_Should_ReportFOAM206_When_AQualifiedMethodGroupNeedsATypeArgument(
        string group,
        string operation,
        string operand)
    {
        // arrange
        var imports = operand == "Edit.Hold" ? "using Shop; using Edit = Shop.Clients.Write;" : "using Shop;";
        var test = Create(imports, $"{group}.Delete(1).{operation}({operand})");
        AddHold(test, GenericHold, group == "Clients.Write");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity == DiagnosticSeverity.Error));
        var issue = Assert.Single(await run.AnalyzeAsync(), static issue => issue.Severity == DiagnosticSeverity.Error);
        Assert.Equal("FOAM206", issue.Id);
        Assert.Equal(
            operand,
            issue
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(issue.Location.SourceSpan));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_RetainTheErrorContract_When_AQualifiedGenericMethodGroupHasNoPlan(bool withCaller)
    {
        // arrange
        var test = Create("using Shop;", "Clients.Write.Delete(1).Then(Clients.Write.Hold)");
        AddHold(
            test,
            """
            [Step] public sealed partial record Hold<T>(T Value)
            {
                private Result<int> Execute() => Flow.Error(new Refused());
            }
            """,
            nested: true);
        test.Add("namespace Shop; public sealed record Refused;", "Refused.cs");
        if (withCaller)
        {
            test.Add(
                """
                using Foam;
                namespace App;
                [Step] public sealed partial record Outer
                {
                    private IStep<int> Execute() => Steps.Change();
                }
                """,
                "Outer.cs");
        }

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Equal(["FOAM206"], (await run.AnalyzeAsync()).Select(static issue => issue.Id));
        var step = withCaller ? "Outer" : "Change";
        Assert.Equal(
            ["Shop.Missing", "Shop.Refused"],
            ReadErrorTypes(run.Output.GetTypeByMetadataName($"App.{step}+Error")));
    }

    [Fact]
    public async Task Link_Should_ReportFOAM403_When_AQualifiedGenericMethodGroupNeedsACondition()
    {
        // arrange
        var test = Create("using Shop;", "Clients.Write.Delete(1).Then(Clients.Write.Hold)");
        AddHold(
            test,
            GenericHold.Replace("T Value", "[Requires<CanWrite>] T Value", StringComparison.Ordinal),
            nested: true);
        test.Add("namespace Shop; public sealed class CanWrite;", "CanWrite.cs");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Equal(["FOAM206", "FOAM403"], (await run.AnalyzeAsync()).Select(static issue => issue.Id).Order());
    }

    [Theory]
    [InlineData("Clients.Write.Delete(1)", true)]
    [InlineData("Delete(1)", false)]
    public void Link_Should_RequireAFactoryQualifier_When_AGroupedStepCallsItsNeighbour(string expression, bool valid)
    {
        // arrange
        var source = Group
            .Replace(
                "[Step] public sealed partial record Forward<T>(IStep<T> Next)",
                "[Step] public sealed partial record Forward",
                StringComparison.Ordinal)
            .Replace(
                "private IStep<T> Execute() => Next;",
                $"private IStep<int> Execute() => {expression};",
                StringComparison.Ordinal);
        var test = new CompilationTest(source, withImplementationOutput: true);

        // act
        var run = test.Run();

        // assert
        if (valid)
        {
            run.AssertValid();
            Assert.Equal(
                ["Shop.Missing"],
                ReadErrorTypes(run.Output.GetTypeByMetadataName("Shop.Clients+Write+Forward+Error")));
        }
        else
        {
            Assert.Equal(["FOAM210"], run.GeneratorDiagnostics.Select(static issue => issue.Id));
        }
    }

    [Fact]
    public void Link_Should_KeepAnAuthoredMethod_When_CSharpTakesItBeforeAFactory()
    {
        // arrange
        var test = Create("using Shop;", "Clients.Write.Delete(1)");
        test.Replace(
            "Group.cs",
            Group
                .Replace(
                    "[Step] public sealed partial record Delete(int Id)",
                    "public static IStep<int> Delete(int id) => Flow.Ok(id);\n"
                        + "[Step] public sealed partial record Delete<T>(T Id)",
                    StringComparison.Ordinal)
                .Replace(
                    "Id < 0 ? Flow.Error(new Missing()) : Flow.Ok(Id + 1)",
                    "Flow.Ok(1)",
                    StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        Assert.Equal(["FOAM212"], run.GeneratorDiagnostics.Select(static issue => issue.Id));
    }

    private static void AddHold(CompilationTest test, string declaration, bool nested)
    {
        var source = nested
            ? Group
            : Group
                .Replace("    public static partial class Write\n    {\n", "", StringComparison.Ordinal)
                .Replace("\n    }\n}", "\n}", StringComparison.Ordinal);
        test.Replace(
            "Group.cs",
            source.Replace(
                "[Step] public sealed partial record Forward<T>",
                declaration + "\n[Step] public sealed partial record Forward<T>",
                StringComparison.Ordinal));
    }

    private static IEnumerable<string>? ReadErrorTypes(INamedTypeSymbol? error)
        => error
            ?.GetUnionCaseFactories()
            .SelectMany(static factory => factory.Parameters)
            .Select(static parameter => parameter.Type.ToDisplayString());

    private static async Task<int> RunAsync(RunResult run)
    {
        var context = new AssemblyLoadContext(nameof(StepGroupBindingTests), isCollectible: true);
        try
        {
            using var image = new MemoryStream();
            var emit = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
            image.Position = 0;
            var probe = context.LoadFromStream(image).GetType("App.Probe", throwOnError: true)!;
            return await (Task<int>)probe.GetMethod("RunAsync")!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }
    }

    private static CompilationTest Create(string imports, string expression, int? id = null)
    {
        var test = new CompilationTest(
            $$"""
            {{imports}}
            using System.Threading.Tasks;
            using Foam;
            namespace App;
            [Step] public sealed partial record Change{{(id is null ? "" : "(int Id)")}}
            {
                private IStep<int> Execute() => {{expression}};
            }
            public static class Probe
            {
                public static async Task<int> RunAsync()
                    => (await new Change({{id}}).RunAsync(StepRuntime.Default.CreateContext())).Value;
            }
            """,
            withImplementationOutput: true);
        test.Add(Group, "Group.cs");
        return test;
    }
}
