using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class UnknownStepTests
{
    private const string DiagnosticId = "FOAM210";
    private const string Docs = "See https://chillicream.com/docs/foam/diagnostics/foam210 or docs/diagnostics/foam210.md in the Foam package.";
    private const string Projects = """
        using Foam;
        using static Foam.Flow;

        namespace Projects;

        public readonly record struct ProjectId(int Value);

        [Step]
        public partial record LoadProject(ProjectId Id)
        {
            private Result<int> Execute() => Ok(Id.Value);
        }
        """;

    private const string GroupedProjects = """
        using Foam;
        using static Foam.Flow;

        namespace Projects;

        public readonly record struct ProjectId(int Value);

        public static partial class S
        {
            [Step]
            public partial record LoadProject(ProjectId Id)
            {
                private Result<int> Execute() => Ok(Id.Value);
            }
        }
        """;

    [Theory]
    [InlineData("LoadProjcet")]
    [InlineData("LOADPROJECT")]
    public void Bind_Should_SuggestTheStepSignature_When_TheCallIsMisspelled(string call)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using Projects;

            [Step]
            public partial record Read(ProjectId Id)
            {
                private IStep<int> Execute() => {{call}}(Id);
            }
            """);
        test.Add(Projects, "Projects.cs");

        // act
        var run = test.Run();

        // assert
        var issue = AssertUnknownStep(run, call);
        Assert.Equal($"No step named '{call}'. Write 'new Projects.LoadProject(...)'. " + Docs, issue.GetMessage());
        Assert.Equal("new Projects.LoadProject(ProjectId)", issue.Properties["foam.candidates"]);
        Assert.Equal("new Projects.LoadProject", issue.Properties["foam.fix"]);
    }

    [Fact]
    public void Bind_Should_SuggestTheConstructor_When_TheQualifiedStepIsMisspelled()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using Projects;

            [Step]
            public partial record Read(ProjectId Id)
            {
                private IStep<int> Execute() => Projects.LoadProjcet(Id);
            }
            """);
        test.Add(Projects, "Projects.cs");

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal(DiagnosticId, issue.Id);
        Assert.Equal("No step named 'LoadProjcet' in 'Projects'. Write 'new Projects.LoadProject(...)'. "
            + Docs, issue.GetMessage());
        Assert.Equal("new Projects.LoadProject(ProjectId)", issue.Properties["foam.candidates"]);
        Assert.Equal("new Projects.LoadProject", issue.Properties["foam.fix"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Bind_Should_SuggestTheConstructor_When_ATopLevelStepIsCalledByName(bool referenced)
    {
        // arrange
        const string billing = """
            using Foam;
            using static Foam.Flow;

            namespace Billing;

            [Step]
            public partial record Archive(int Id)
            {
                private Result<int> Execute() => Ok(Id);
            }
            """;
        var reference = referenced ? new CompilationTest(billing, name: "Billing").Run().EmitReference() : null;
        var test = new CompilationTest("""
            using Foam;

            [Step]
            public partial record Read(int Id)
            {
                private IStep<int> Execute() => Archive(Id);
            }
            """, reference: reference);
        if (!referenced)
        {
            test.Add(billing, "Billing.cs");
        }

        // act
        var run = test.Run();

        // assert
        var issue = AssertUnknownStep(run, "Archive");
        Assert.Equal("'Archive' is a top-level step and has no factory method. "
            + "Write 'new Billing.Archive(...)'. " + Docs, issue.GetMessage());
        Assert.Equal("new Billing.Archive(int)", issue.Properties["foam.candidates"]);
        Assert.Equal("new Billing.Archive", issue.Properties["foam.fix"]);
    }

    [Theory]
    [InlineData("", "new Billing.Archive")]
    [InlineData("public Archive(string text) : this(text.Length) { }", "")]
    public void Bind_Should_SuggestOnlyAnEligibleConstructor_When_TheStepIsHandwritten(
        string extraConstructor,
        string fix)
    {
        // arrange
        var library = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            namespace Billing;

            [StepContract]
            public sealed record Archive(int Id) : IStep<int>
            {
                {{extraConstructor}}
                public static Plan<Archive, int> Plan { get; } = new(
                    PlanNode.LeafAsync<Archive, int>(static (ref step, _) => new(Ok(step.Id)), CallContract.Empty, []));
                IPlan<int> IStep<int>.Plan => Plan;
            }
            """,
            "Library").Run();
        var test = new CompilationTest(
            """
            using Foam;

            [Step] public sealed partial record Read(int Id)
            {
                private IStep<int> Execute() => Archive(Id);
            }
            """,
            reference: library.EmitReference());

        // act
        var issue = AssertUnknownStep(test.Run(), "Archive");

        // assert
        Assert.Equal(fix, issue.Properties["foam.fix"]);
        Assert.Equal(fix.Length == 0 ? "" : "new Billing.Archive(int)", issue.Properties["foam.candidates"]);
    }

    [Fact]
    public void Bind_Should_OmitTheFix_When_ATopLevelStepIsGeneric()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            namespace App;

            [Step] public sealed partial record Read
            {
                private IStep<int> Execute() => Fetch<int>(1);
            }
            """);
        test.Add("""
            using Foam;
            namespace Storage;

            [Step] public sealed partial record Fetch<TValue>(TValue Input)
            {
                private TValue Execute() => Input;
            }
            """, "Storage.cs");

        // act
        var issue = AssertUnknownStep(test.Run(), "Fetch");

        // assert
        Assert.Equal("'Fetch' is a top-level step and has no factory method. "
            + "Write 'new Storage.Fetch<TValue>(...)'. " + Docs, issue.GetMessage());
        Assert.Equal("", issue.Properties["foam.fix"]);
    }

    [Fact]
    public void Bind_Should_SuggestAGroup_When_ATopLevelWrapperIsChained()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            namespace App;

            [Step] public sealed partial record Read
            {
                private IStep<int> Execute() => Flow.Ok(1).Around();
            }
            """);
        test.Add("""
            using Foam;
            namespace Storage;

            [Step] public sealed partial record Around<TValue>(IStep<TValue> Child)
            {
                private IStep<TValue> Execute() => Child;
            }
            """, "Storage.cs");

        // act
        var issue = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal(DiagnosticId, issue.Id);
        Assert.Equal("'Around' is a top-level step and has no factory method. Put 'Around' into a partial class, "
            + "such as 'Operators', and import 'using static Storage.OperatorsExtensions;'. " + Docs, issue.GetMessage());
        Assert.Equal("", issue.Properties["foam.fix"]);
    }

    [Fact]
    public void Bind_Should_NameTheMissingImport_When_AnAuthoredWrapperIsChained()
    {
        // arrange
        var test = new CompilationTest(
            """
            using System;
            using Foam;
            namespace App;

            [Step] public sealed partial record Read
            {
                private IStep<int> Execute() => Flow.Ok(1).Timeout(TimeSpan.FromSeconds(5));
            }
            """,
            withResilience: true);

        // act
        var issue = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal(DiagnosticId, issue.Id);
        Assert.Equal("'Timeout' is declared in 'Foam.Resilience' but not imported here. " + Docs, issue.GetMessage());
        Assert.Equal("", issue.Properties["foam.fix"]);
    }

    [Fact]
    public void Bind_Should_ExplainWhereStepsAreDeclared_When_NoCandidateMatches()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using static Projects.SExtensions;

            [Step]
            public partial record Read
            {
                private IStep<int> Execute() => Unrelated();
            }
            """);
        test.Add(GroupedProjects, "Projects.cs");

        // act
        var run = test.Run();

        // assert
        var issue = AssertUnknownStep(run, "Unrelated");
        Assert.Contains("Steps are declared as '[Step]' records", issue.GetMessage());
        Assert.DoesNotContain("Did you mean", issue.GetMessage());
        Assert.Empty(issue.Properties["foam.candidates"]!);
        Assert.Empty(issue.Properties["foam.fix"]!);
    }

    [Fact]
    public void Bind_Should_LeaveAnUnresolvedScalarHelperToCSharp_When_UsedAsAnInput()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using Projects;
            using static Projects.SExtensions;

            [Step]
            public partial record Read
            {
                private IStep<int> Execute() => LoadProject(FromRequest());
            }
            """);
        test.Add(GroupedProjects, "Projects.cs");

        // act
        var run = test.Run();

        // assert
        Assert.DoesNotContain(run.GeneratorDiagnostics, issue => issue.Id == DiagnosticId);
        Assert.Contains(run.Output.GetDiagnostics(TestContext.Current.CancellationToken), issue => issue.Id == "CS0103");
    }

    [Fact]
    public void Bind_Should_ClearTheDiagnostic_When_TheMissingStepIsAdded()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using static Projects.SExtensions;

            [Step]
            public partial record Read
            {
                private IStep<int> Execute() => LoadProject(default);
            }
            """);
        AssertUnknownStep(test.Run(), "LoadProject");

        // act
        test.Add(GroupedProjects, "Projects.cs");
        var edited = test.Run();
        var fresh = test.RunFresh();

        // assert
        edited.AssertValid();
        fresh.AssertValid();
        Assert.Equal(
            fresh.Result.GeneratedSources.Select(static source => (source.HintName, source.SourceText.ToString())),
            edited.Result.GeneratedSources.Select(static source => (source.HintName, source.SourceText.ToString())));
    }

    [Theory]
    [InlineData(false, "using Shop;", "GetById(Id)", "Clients.GetById", "GetById")]
    [InlineData(true, "using Shop;", "GetById(Id)", "Clients.GetById", "GetById")]
    [InlineData(false, "using Shop;", "Clients.GetByDI(Id)", "GetById", "GetByDI")]
    [InlineData(true, "using Shop;", "Clients.GetByDI(Id)", "GetById", "GetByDI")]
    [InlineData(false, "using Shop;", "Forward(Flow.Ok(Id))", "using static Shop.OperatorsExtensions;", "")]
    [InlineData(true, "using Shop;", "Forward(Flow.Ok(Id))", "using static Shop.OperatorsExtensions;", "")]
    [InlineData(false, "", "Shop.Clients.GetById(Id)", "using Shop;", "")]
    [InlineData(true, "", "Shop.Clients.GetById(Id)", "using Shop;", "")]
    public async Task Bind_Should_SuggestACompilableFix_When_AGroupedFactoryIsNotFound(
        bool referenced,
        string import,
        string call,
        string expected,
        string replace)
    {
        // arrange
        var source = $$"""
            {{import}}
            using Foam;
            namespace App;
            [Step] public sealed partial record Read(int Id)
            {
                private IStep<int> Execute() => {{call}};
            }
            """;
        const string shop = """
            using Foam;
            namespace Shop;
            public static partial class Clients
            {
                [Step] public sealed partial record GetById(int Id)
                {
                    private int Execute() => Id;
                }
            }
            public static partial class Operators
            {
                [Step] public sealed partial record Forward<T>(IStep<T> Next)
                {
                    private IStep<T> Execute() => Next;
                }
            }
            """;
        var reference = referenced ? new CompilationTest(shop, "Shop").Run().EmitReference() : null;
        var test = new CompilationTest(source, reference: reference);
        if (!referenced)
        {
            test.Add(shop, "Shop.cs");
        }
        test.Add(
            """
            using Foam;
            namespace Other;
            public static partial class Clients
            {
                [Step] public sealed partial record GetByDx(int Id)
                {
                    private int Execute() => Id;
                }
            }
            """,
            "Other.cs");

        // act
        var run = test.Run();
        var issue = Assert.Single(run.GeneratorDiagnostics);
        var fix = issue.Properties["foam.fix"]!;
        var edited =
            replace.Length == 0
                ? fix + "\n" + source
                : source.Replace(call, call.Replace(replace, fix, StringComparison.Ordinal), StringComparison.Ordinal);
        test.Replace("Steps.cs", edited);

        // assert
        if (import.Length == 0)
        {
            var errors = run
                .Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity == DiagnosticSeverity.Error);
            Assert.Equal(["CS1955"], errors.Select(static issue => issue.Id));
        }
        Assert.Equal(DiagnosticId, issue.Id);
        Assert.Equal(expected, fix);
        var repaired = test.Run();
        repaired.AssertValid();
        Assert.Empty(await repaired.AnalyzeAsync());
    }

    private static Diagnostic AssertUnknownStep(RunResult run, string name)
    {
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal(DiagnosticId, issue.Id);
        Assert.Equal("Unknown step", issue.Descriptor.Title.ToString());
        Assert.Equal("docs/diagnostics/foam210.md", issue.Properties["foam.docs"]);
        var source = run.Input.SyntaxTrees.Single(tree => tree.FilePath == "Steps.cs").GetText();
        Assert.Equal(name, source.ToString(issue.Location.SourceSpan));
        Assert.Contains(run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            error => error.Id == "CS0103" && error.Location.SourceSpan.Contains(issue.Location.SourceSpan));
        return issue;
    }
}
