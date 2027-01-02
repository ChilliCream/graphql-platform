using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class StepGroupTests
{
    private const string Leaf = """
        [Step] public sealed partial record GetById(int Id) { private int Execute() => Id; }
        """;

    private const string Header = """
        using System.Threading.Tasks;
        using Foam;

        """;

    [Theory]
    [InlineData("namespace Shop; public static partial class Clients { " + Leaf + " }", "new Clients.GetById(1)")]
    [InlineData("namespace Shop; public partial class Clients { " + Leaf + " }", "Clients.GetById(1)")]
    [InlineData("namespace Shop; public abstract partial class Clients { " + Leaf + " }", "Clients.GetById(1)")]
    [InlineData(
        "namespace Shop; public static partial class Clients { public static partial class Write { " + Leaf + " } }",
        "Clients.Write.GetById(1)")]
    [InlineData("public static partial class Clients { " + Leaf + " }", "Clients.GetById(1)")]
    [InlineData(
        "namespace Shop; public partial record Clients { private Clients() { } " + Leaf + " }",
        "Clients.GetById(1)")]
    [InlineData("namespace Shop; internal static partial class Clients { " + Leaf + " }", "Clients.GetById(1)")]
    [InlineData(
        "public static partial class Clients { [Step] public readonly partial record struct GetById(int Id)"
            + " { private int Execute() => Id; } }",
        "Clients.GetById(1)")]
    [InlineData(
        "public static partial class Clients { "
            + Leaf
            + " [Step] public sealed partial record GetById<T>(T Value) { private T Execute() => Value; } }",
        "Flow.Ok(Clients.GetById<int>(3).Value - Clients.GetById(2).Id)")]
    public async Task Generate_Should_RunTheStep_When_DeclaredInAPartialGroup(string declaration, string expression)
    {
        // arrange
        var test = Create(declaration, expression);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(1, await ExecuteAsync(run));
    }

    [Theory]
    [InlineData("")]
    [InlineData("private ")]
    [InlineData("private protected ")]
    public async Task Generate_Should_OmitTheFactory_When_TheStepIsNotAssemblyAccessible(string accessibility)
    {
        // arrange
        var test = Create(
            $$"""
            namespace Shop;
            public partial class Clients
            {
                [Step] {{accessibility}}sealed partial record GetById(int Id) { private int Execute() => Id; }
                public static IStep<int> Read() => new GetById(1);
            }
            """,
            "Clients.Read()");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(1, await ExecuteAsync(run));
        Assert.Null(run.Output.GetTypeByMetadataName("Shop.ClientsExtensions"));
    }

    [Fact]
    public async Task Generate_Should_OmitTheFactory_When_AContainingTypeIsPrivate()
    {
        // arrange
        var test = Create(
            """
            namespace Shop;
            public static partial class Clients
            {
                private static partial class Read
                {
                    [Step] public sealed partial record GetById(int Id) { private int Execute() => Id; }
                }

                public static IStep<int> Lookup() => new Read.GetById(1);
            }
            """,
            "Clients.Lookup()");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(1, await ExecuteAsync(run));
        Assert.Null(run.Output.GetTypeByMetadataName("Shop.Clients_ReadExtensions"));
    }

    [Fact]
    public async Task Generate_Should_KeepTheFactoriesSeparate_When_TheGroupNamesShareTheirLetters()
    {
        // arrange
        var test = Create(
            "namespace Shop; public static partial class A { public static partial class B { "
                + Leaf
                + " } }"
                + " public static partial class AB { "
                + Leaf
                + " }",
            "Flow.Ok(A.B.GetById(2).Id + AB.GetById(3).Id)");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(5, await ExecuteAsync(run));
        Assert.Equal(
            ["Shop.ABExtensions", "Shop.A_BExtensions"],
            run.Output.Assembly.GlobalNamespace.GetNamespaceMembers()
                .Single(ns => ns.Name == "Shop")
                .GetTypeMembers()
                .Where(type => type.Name.EndsWith("Extensions", StringComparison.Ordinal))
                .Select(type => type.ToDisplayString())
                .Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Generate_Should_EmitEachFactoryOnce_When_AGroupSpansThreeFiles()
    {
        // arrange
        var test = Create(
            "namespace Shop; public static partial class Clients { " + Leaf + " }",
            "Flow.Ok(Clients.GetById(1).Id + Clients.First(2).Id + Clients.Last(3).Id)");
        test.Add(
            Header
                + "namespace Shop; public static partial class Clients { "
                + Leaf.Replace("GetById", "First", StringComparison.Ordinal)
                + " }",
            "First.cs");
        test.Add(
            Header
                + "namespace Shop; public static partial class Clients { "
                + Leaf.Replace("GetById", "Last", StringComparison.Ordinal)
                + " }",
            "Last.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(6, await ExecuteAsync(run));
    }

    [Theory]
    [InlineData("Clients.Forward(Flow.Ok(1))", "public")]
    [InlineData("Flow.Ok(1).Forward()", "public")]
    [InlineData("Clients.Forward(Flow.Ok(1))", "internal")]
    public async Task Generate_Should_WriteSeparateFactories_When_AGroupedWrapperHasAChainedForm(
        string expression,
        string visibility)
    {
        // arrange
        var test = Create(
            $$"""
            namespace Shop;
            public static partial class Clients
            {
                [Step] public sealed partial record Forward<T>(IStep<T> Next)
                {
                    private IStep<T> Execute() => Next;
                }
            }
            {{visibility}} static partial class ClientsExtensions { }
            """,
            expression);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(1, await ExecuteAsync(run));
        Assert.Equal(
            "Shop.ClientsStepExtensions",
            run.Output.GetTypeByMetadataName("Shop.ClientsStepExtensions")?.ToDisplayString());
    }

    [Fact]
    public async Task Generate_Should_EmitAPlanInTheGroup_When_AGroupedStepIsAComposition()
    {
        // arrange
        var test = Create(
            """
            namespace Shop;
            public static partial class Clients
            {
                public static partial class Write
                {
                    [Step] public sealed partial record Delete(int Id)
                    {
                        private IStep<int> Execute() => Flow.Ok(Id).Map(value => value + 1);
                    }
                }
            }
            """,
            "Clients.Write.Delete(1)");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(2, await ExecuteAsync(run));
        Assert.Contains(
            run.Result.GeneratedSources,
            source => source.HintName == "Foam.PlanNodes.Shop.Clients.Write.Delete.0.g.cs");
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("new Find(Id)", "private int Execute() => Id;")]
    [InlineData("new Find(Id)", "private IStep<int> Execute() => Flow.Ok(Id);")]
    [InlineData(
        "new Find(Id)",
        "private IStep<int> Execute() => new Read(Id); "
            + "[Step] private sealed partial record Read(int Id) { private int Execute() => Id; }")]
    [InlineData("Read()", "private int Execute() => Id;", "private IStep<int> Read() => new Find(Id);")]
    public async Task Generate_Should_RunWithoutAFactory_When_AnOperationConstructsAPrivateStep(
        string expression,
        string body,
        string helper = "")
    {
        // arrange
        var test = Create(
            $$"""
            namespace Shop;
            [Step] public sealed partial record GetClient(int Id)
            {
                private IStep<int> Execute() => {{expression}};
                {{helper}}
                [Step] private sealed partial record Find(int Id) { {{body}} }
            }
            """,
            "new GetClient(1)");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(1, await ExecuteAsync(run));
        Assert.Null(run.Output.GetTypeByMetadataName("Shop.GetClientExtensions"));
        Assert.Contains(
            run.Result.GeneratedSources,
            source =>
                source.HintName.StartsWith("Foam.Leaf.Shop.GetClient.Find.", StringComparison.Ordinal)
                || source.HintName.StartsWith("Foam.PlanNodes.Shop.GetClient.Find.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Generate_Should_RunTheConstructedStep_When_APrivateLeafIsGeneric()
    {
        // arrange
        var test = Create(
            """
            namespace Shop;
            [Step] public sealed partial record GetClient(int Id)
            {
                private IStep<int> Execute() => new Echo<int>(Id);
                [Step] private sealed partial record Echo<T>(T Value)
                {
                    private T Execute() => Value;
                }
            }
            """,
            "new GetClient(1)");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(1, await ExecuteAsync(run));
    }

    [Theory]
    [InlineData("[Requires<Allowed>]", "", "new Find(Id)", "FOAM401")]
    [InlineData("", "[Requires<Allowed>]", "new Find(Id + 1)", "FOAM401")]
    [InlineData("", "[Requires<Allowed>]", "ReadValue(Id + 1)", "FOAM401")]
    [InlineData("", "[Requires<Allowed>]", "ReadValue(Id)", null)]
    [InlineData("", "[Requires<Allowed>]", "new Find(Id)", null)]
    [InlineData("", "", "new Find(Id)", "FOAM401")]
    [InlineData("", "", "from allowed in new Check(Id) select new Find(Id)", "FOAM401")]
    [InlineData("", "", "new Check(Id).Then(allowed => allowed ? Flow.Ok(new Find(Id)) : Flow.Ok(0))", null)]
    public void Generate_Should_CheckTheActualInput_When_AConditionIsRequiredByAPrivateStep(
        string scope,
        string requires,
        string body,
        string? expected)
    {
        // arrange
        var conditionAtEntry = scope.Length != 0 || requires.Length != 0;
        var test = new CompilationTest(
            Header
                + $$"""
                {{(conditionAtEntry ? "public sealed class Allowed;" : "")}}
                [Step] {{scope}}
                public sealed partial record Read({{requires}} int Id)
                {
                    {{(conditionAtEntry ? "" : "private sealed class Allowed;")}}
                    private IStep<int> Execute() => {{body}};
                    {{(body.StartsWith("ReadValue", StringComparison.Ordinal)
                        ? "private static IStep<int> ReadValue(int id) => new Find(id);"
                        : "")}}

                    [Step] private sealed partial record Check([Proves<Allowed>(When = true)] int Id)
                    {
                        private bool Execute() => Id > 0;
                    }
                    [Step] private sealed partial record Find([Requires<Allowed>] int Id)
                    {
                        private int Execute() => Id;
                    }
                }
                """,
            withImplementationOutput: true);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(expected is null ? [] : [expected], run.GeneratorDiagnostics.Select(issue => issue.Id));
        AssertNoCompilerErrors(run);
    }

    [Theory]
    [InlineData("", "", true, "FOAM501")]
    [InlineData("[Requires<WriteScope>]", "", true, null)]
    [InlineData("[Requires<WriteScope>]", "", false, "FOAM501")]
    [InlineData("", "[Requires<WriteScope>]", true, null)]
    [InlineData("", "[Requires<WriteScope>]", false, "FOAM501")]
    public void Generate_Should_EnforceTheScopeAtTheCallSite_When_ACompositionUsesAPrivateStep(
        string group,
        string operation,
        bool provide,
        string? expected)
    {
        // arrange
        const string call = "new Write.Save()";
        var body = provide ? $"Flow.Provide({call}, new WriteScope())" : call;
        var test = new CompilationTest(
            Header
                + $$"""
                public sealed class WriteScope;
                {{group}} public static partial class Write
                {
                    [Step] {{operation}} public sealed partial record Save
                    {
                        private IStep<int> Execute() => new Store();
                        [Step, Requires<WriteScope>] private sealed partial record Store
                        {
                            private int Execute([Scoped] WriteScope scope) => 1;
                        }
                    }
                }
                [Step] public sealed partial record Run
                {
                    private IStep<int> Execute() => {{body}};
                }
                """,
            withImplementationOutput: true);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(expected is null ? [] : [expected], run.GeneratorDiagnostics.Select(issue => issue.Id));
        AssertNoCompilerErrors(run);
    }

    [Theory]
    [InlineData("", "[Requires<WriteScope>]", "FOAM501")]
    [InlineData("[Requires<WriteScope>]", "", null)]
    public void Generate_Should_InheritOnlyGroupScopes_When_AnEnclosingTypeDeclaresARequirement(
        string group,
        string operation,
        string? expected)
    {
        // arrange
        var test = new CompilationTest(
            Header
                + $$"""
                public sealed class WriteScope;
                {{group}} public static partial class Write
                {
                    [Step] {{operation}} public sealed partial record Save
                    {
                        private IStep<int> Execute() => new Store();
                        [Step] private sealed partial record Store
                        {
                            private IStep<int> Execute() => new Commit();
                            [Step, Requires<WriteScope>] private sealed partial record Commit
                            {
                                private int Execute() => 1;
                            }
                        }
                    }
                }
                """,
            withImplementationOutput: true);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(expected is null ? [] : [expected], run.GeneratorDiagnostics.Select(issue => issue.Id));
        AssertNoCompilerErrors(run);
    }

    [Theory]
    [InlineData("internal")]
    [InlineData("public")]
    public void Generate_Should_ReportFOAM101_When_AStepInsideAStepIsNotPrivate(string accessibility)
    {
        // arrange
        var test = new CompilationTest(
            Header
                + $$"""
                namespace Shop;
                [Step] public partial record GetClient
                {
                    private int Execute() => 1;
                    [Step] {{accessibility}} sealed partial record Find { private int Execute() => 1; }
                }
                """);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM101", issue.Id);
        Assert.Equal(
            "'Shop.GetClient.Find' is inside the step 'Shop.GetClient' and is not private. "
                + "Declare it as 'private', or move it into a partial class that is not a step."
                + DiagnosticMessages.Docs("FOAM101"),
            issue.GetMessage());
        AssertNoCompilerErrors(run);
    }

    [Theory]
    [InlineData("Plan", false)]
    [InlineData("Result", false)]
    [InlineData("Error", false)]
    [InlineData("Handler", true)]
    public void Generate_Should_ReportFOAM107_When_APrivateStepHasAReservedMemberName(string name, bool message)
    {
        // arrange
        var test = new CompilationTest(
            Header
                + $$"""
                public sealed record Missing;
                [Step] public sealed partial record Read {{(message ? ": Mocha.Mediator.ICommand<int>" : "")}}
                {
                    private IStep<int> Execute() => {{(name == "Error" ? "new Find()" : "Flow.Ok(1)")}};
                    [Step] private sealed partial record {{name}} { private int Execute() => 1; }
                    [Step] private sealed partial record Find
                    {
                        private Result<int> Execute() => Flow.Error(new Missing());
                    }
                }
                """,
            withMocha: message,
            withImplementationOutput: true);

        // act
        var run = test.Run();

        // assert
        var expected =
            $"'Read' declares reserved member '{name}'. Foam reserves '{name}' on this step. "
            + $"Rename '{name}' to a non-reserved name and update its uses."
            + DiagnosticMessages.Docs("FOAM107");
        Assert.Contains(run.GeneratorDiagnostics, issue => issue.GetMessage() == expected);
        Assert.All(run.GeneratorDiagnostics, issue => Assert.Equal("FOAM107", issue.Id));
        AssertNoCompilerErrors(run);
    }

    [Fact]
    public void Generate_Should_KeepTheBaseRequirement_When_AReferencedStepIsDerivedInsideAnOperation()
    {
        // arrange
        var library = new CompilationTest(
            Header
                + """
                namespace Library;
                public sealed class Allowed;
                [Step] public partial record Find([Requires<Allowed>] int Id)
                {
                    private int Execute() => Id;
                }
                """,
            "Library").Run();
        library.AssertValid();
        var test = new CompilationTest(
            Header
                + """
                using Library;
                [Step] public sealed partial record Read(int Id)
                {
                    private IStep<int> Execute() => new Derived(Id);
                    [Step] private sealed partial record Derived(int Key) : Find(Key)
                    {
                        private int Execute() => Key;
                    }
                }
                """,
            reference: library.EmitReference(metadataOnly: true),
            withImplementationOutput: true);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM401", Assert.Single(run.GeneratorDiagnostics).Id);
        AssertNoCompilerErrors(run);
    }

    [Fact]
    public void Generate_Should_ReportFOAM222_When_AnErrorEscapesAPrivateStep()
    {
        // arrange
        var test = new CompilationTest(
            Header
                + """
                [Step] public sealed partial record Read
                {
                    private IStep<int> Execute() => new Find();
                    [Step] private sealed partial record Find
                    {
                        public sealed record Missing;
                        private Result<int> Execute() => Flow.Error(new Missing());
                    }
                }
                """,
            withImplementationOutput: true);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM222", issue.Id);
        Assert.Equal(
            "Generated code cannot expose the inaccessible type 'global::Read.Find' used in 'Read.Find'. "
                + "Make the type accessible to generated code: use a public type for a public step, "
                + "or an internal type for an internal step."
                + DiagnosticMessages.Docs("FOAM222"),
            issue.GetMessage());
        var compilerError = Assert.Single(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal("CS0029", compilerError.Id);
        Assert.Same(run.Input.SyntaxTrees.Single(), compilerError.Location.SourceTree);
    }

    [Theory]
    [InlineData("public static class Clients", "public static partial class Clients")]
    [InlineData("public record Clients", "public partial record Clients")]
    public void Generate_Should_ReportFOAM101_When_TheContainerIsNotPartial(string declaration, string fix)
    {
        // arrange
        var test = new CompilationTest(Header + $"{declaration} {{ {Leaf} }}");

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM101", issue.Id);
        Assert.Equal(
            $"'Clients.GetById' is inside 'Clients', which is not partial. Declare it as '{fix}'."
                + DiagnosticMessages.Docs("FOAM101"),
            issue.GetMessage());
        AssertNoCompilerErrors(run);
    }

    [Theory]
    [InlineData("public partial class Clients<T>")]
    [InlineData("public partial struct Clients")]
    [InlineData("public partial record struct Clients")]
    [InlineData("public partial interface Clients")]
    public void Generate_Should_ReportFOAM101_When_TheContainerCannotHoldSteps(string declaration)
    {
        // arrange
        var test = new CompilationTest(Header + $"{declaration} {{ {Leaf} }}");

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM101", issue.Id);
        Assert.Equal(
            "'Clients.GetById' is inside 'Clients', which cannot contain steps. "
                + "Put the step into a partial class or record class that has no type parameters, or into a namespace."
                + DiagnosticMessages.Docs("FOAM101"),
            issue.GetMessage());
        AssertNoCompilerErrors(run);
    }

    [Theory]
    [InlineData("public class ClientsExtensions", "ClientsExtensions")]
    [InlineData("public static class ClientsExtensions", "ClientsExtensions")]
    [InlineData("public partial class ClientsExtensions", "ClientsExtensions")]
    [InlineData("public class ClientsStepExtensions", "ClientsStepExtensions")]
    public void Generate_Should_ReportFOAM108_When_ATypeConflictsWithTheGroupsFactoryClass(
        string declaration,
        string name)
    {
        // arrange
        var test = new CompilationTest(
            Header
                + $$"""
                public static partial class Clients
                {
                    [Step] public sealed partial record Forward<T>(IStep<T> Next)
                    {
                        private IStep<T> Execute() => Next;
                    }
                    [Step] public sealed partial record AlsoForward<T>(IStep<T> Next)
                    {
                        private IStep<T> Execute() => Next;
                    }
                }
                {{declaration}} { }
                """);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM108", issue.Id);
        Assert.Equal(
            $"'{name}' has the name of the class that Foam generates for the group 'Clients'. Rename '{name}'."
                + DiagnosticMessages.Docs("FOAM108"),
            issue.GetMessage());
        var site = issue.Location.GetLineSpan();
        var tree = run.Input.SyntaxTrees.Single(tree => tree.FilePath == site.Path);
        var text = tree.GetText(TestContext.Current.CancellationToken);
        Assert.Equal(declaration + " { }", text.Lines[site.StartLinePosition.Line].ToString());
        AssertNoCompilerErrors(run);
    }

    [Fact]
    public async Task Generate_Should_EmitOnlyTheFoamError_When_AGroupedPlanIsRejected()
    {
        // arrange
        var test = new CompilationTest(
            Header
                + """
                namespace Shop;
                file record Box(int Value);
                [Step] public partial record Load(int Value) { private int Execute() => Value; }
                public static partial class Clients
                {
                    public static partial class Write
                    {
                        [Step] public sealed partial record Delete
                        {
                            private IStep<int> Execute()
                                => (from value in new Load(1) let box = new Box(value) select box).Map(box => 1);
                        }
                    }
                }
                """,
            withImplementationOutput: true);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM222", Assert.Single(run.GeneratorDiagnostics).Id);
        Assert.Contains(
            run.Result.GeneratedSources,
            source => source.HintName == "Foam.RejectedPlan.Shop.Clients.Write.Delete.0.g.cs");
        AssertNoCompilerErrors(run);
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    private static void AssertNoCompilerErrors(RunResult run)
        => Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

    private static async Task<int> ExecuteAsync(RunResult run)
    {
        run.AssertValid();
        using var image = new MemoryStream();
        var emit = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        image.Position = 0;
        var context = new AssemblyLoadContext(nameof(StepGroupTests), isCollectible: true);
        try
        {
            var probe = context.LoadFromStream(image).GetType("Probe", throwOnError: true)!;
            return await (Task<int>)probe.GetMethod("RunAsync")!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }
    }

    private static CompilationTest Create(string declaration, string expression)
    {
        var test = new CompilationTest(Header + declaration, withImplementationOutput: true);
        test.Add(
            Header
                + $$"""
                {{(declaration.StartsWith("namespace Shop;", StringComparison.Ordinal) ? "using Shop;" : "")}}
                public static class Probe
                {
                    public static async Task<int> RunAsync()
                    {
                        IStep<int> step = {{expression}};
                        var result = await step.RunAsync(StepRuntime.Default.CreateContext());
                        return result.Value;
                    }
                }
                """,
            "Probe.cs");
        return test;
    }
}
