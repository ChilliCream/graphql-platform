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

    [Theory]
    [InlineData("LoadProjcet")]
    [InlineData("LOADPROJECT")]
    public void Bind_Should_SuggestTheStepSignature_When_TheCallIsMisspelled(string call)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using Projects;
            using static Projects.Steps;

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
        Assert.StartsWith($"No step named '{call}'. Did you mean 'LoadProject(ProjectId)'? See ", issue.GetMessage());
        Assert.Equal("Projects.Steps.LoadProject(ProjectId)", issue.Properties["foam.candidates"]);
        Assert.Equal("LoadProject", issue.Properties["foam.fix"]);
    }

    [Fact]
    public void Bind_Should_SuggestTheQualifiedCall_When_TheMisspelledStepIsNotImported()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using Projects;

            [Step]
            public partial record Read(ProjectId Id)
            {
                private IStep<int> Execute() => LoadProjcet(Id);
            }
            """);
        test.Add(Projects, "Projects.cs");

        // act
        var run = test.Run();

        // assert
        var issue = AssertUnknownStep(run, "LoadProjcet");
        Assert.Equal("No step named 'LoadProjcet'. Did you mean 'LoadProject(ProjectId)'? "
            + "Call it as 'Projects.Steps.LoadProject(...)'. " + Docs, issue.GetMessage());
        Assert.Equal("Projects.Steps.LoadProject(ProjectId)", issue.Properties["foam.candidates"]);
        Assert.Equal("Projects.Steps.LoadProject", issue.Properties["foam.fix"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Bind_Should_SuggestAStaticImport_When_AnExactMatchIsNotImported(bool referenced)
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
        Assert.Equal("'Archive' is declared in 'Billing' but not imported here. "
            + "Add 'using static Billing.Steps;' or write 'Billing.Steps.Archive(...)'. " + Docs, issue.GetMessage());
        Assert.Equal("Billing.Steps.Archive(int)", issue.Properties["foam.candidates"]);
        Assert.Equal("using static Billing.Steps;", issue.Properties["foam.fix"]);
    }

    [Fact]
    public void Bind_Should_ExplainWhereStepsAreDeclared_When_NoCandidateMatches()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using static Projects.Steps;

            [Step]
            public partial record Read
            {
                private IStep<int> Execute() => Unrelated();
            }
            """);
        test.Add(Projects, "Projects.cs");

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
            using static Projects.Steps;

            [Step]
            public partial record Read
            {
                private IStep<int> Execute() => LoadProject(FromRequest());
            }
            """);
        test.Add(Projects, "Projects.cs");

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
            using static Projects.Steps;

            [Step]
            public partial record Read
            {
                private IStep<int> Execute() => LoadProject(default);
            }
            """);
        AssertUnknownStep(test.Run(), "LoadProject");

        // act
        test.Add(Projects, "Projects.cs");
        var edited = test.Run();
        var fresh = test.RunFresh();

        // assert
        edited.AssertValid();
        fresh.AssertValid();
        Assert.Equal(
            fresh.Result.GeneratedSources.Select(static source => (source.HintName, source.SourceText.ToString())),
            edited.Result.GeneratedSources.Select(static source => (source.HintName, source.SourceText.ToString())));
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
            error => error.Id == "CS0103" && error.Location.SourceSpan == issue.Location.SourceSpan);
        return issue;
    }
}
