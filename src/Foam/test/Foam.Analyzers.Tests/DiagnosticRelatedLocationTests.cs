using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class DiagnosticRelatedLocationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Report_Should_ListNearestFactoriesFirst_When_TheCallIsAmbiguous(bool grouped)
    {
        // arrange
        var holder = grouped ? "SExtensions" : "Steps";
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static App.Near.{{holder}};
            using static A.{{holder}};
            using static B.{{holder}};
            using static C.{{holder}};
            using static D.{{holder}};
            using static E.{{holder}};
            namespace App;
            [Step] public partial record Run
            {
                private IStep<int> Execute() => Load();
            }
            """);
        foreach (var scope in new[] { "A", "B", "C", "D", "E", "App.Near" })
        {
            const string load =
                "[Foam.Step] public partial record Load { private Foam.Result<int> Execute() => Foam.Flow.Ok(1); }";
            var declaration = grouped ? $"public static partial class S {{ {load} }}" : load;
            test.Add($"namespace {scope}; {declaration}", scope + ".cs");
        }

        // act
        var issue = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        var path = grouped ? "S.Load" : "Load";
        var factory = grouped ? "S.Load()" : "Steps.Load()";
        AssertIssue(
            issue,
            "FOAM202",
            "'Load()' in 'App.Run' matches multiple steps. "
                + $"Candidates: 'App.Near.{path}', 'A.{path}', 'B.{path}', 'C.{path}', 'D.{path}' and 1 more. "
                + $"Name the intended factory explicitly: 'global::App.Near.{factory}', 'global::A.{factory}', "
                + $"'global::B.{factory}', 'global::C.{factory}', 'global::D.{factory}' and 1 more. Do not rely on import order.",
            $"App.Near.{path};A.{path};B.{path};C.{path};D.{path};E.{path}");
        Assert.Empty(issue.AdditionalLocations);
    }

    [Fact]
    public void Report_Should_LinkEveryParticipatingCall_When_ThreeStepsFormACycle()
    {
        // arrange
        var test = new CompilationTest(Composition("A", "B"));
        test.Add(Composition("B", "C"), "B.cs");
        test.Add(Composition("C", "A"), "C.cs");

        // act
        var issue = Assert.Single(test.Run().GeneratorDiagnostics, item => item.Properties["foam.step"] == "App.A");

        // assert
        AssertIssue(issue, "FOAM203", "'App.A' never returns. Every path calls 'A → B → C → A' again. "
            + "Add a path that returns without the recursive call.", "");
        Assert.Collection(issue.AdditionalLocations,
            site => AssertSite(test, site, "Steps.cs", "new B()"),
            site => AssertSite(test, site, "B.cs", "new C()"),
            site => AssertSite(test, site, "C.cs", "new A()"));
    }

    [Fact]
    public void Generate_Should_EmitPlans_When_TheEntryReachesReturningInterlockingCycles()
    {
        // arrange: Entry -> Reader, A -> B -> Reader, Reader -> A or B.
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            namespace App;
            [Step] public partial record Entry(int Depth)
            {
                private IStep<int> Execute() => new Reader(Depth);
            }
            [Step] public partial record A(int Depth)
            {
                private IStep<int> Execute() => Depth == 0 ? new Done() : new B(Depth - 1);
            }
            [Step] public partial record B(int Depth)
            {
                private IStep<int> Execute() => Depth == 0 ? new Done() : new Reader(Depth - 1);
            }
            [Step] public partial record Reader(int Depth)
            {
                private IStep<int> Execute() => Depth == 0 ? new Done() : Depth % 2 == 0
                    ? new A(Depth - 1) : new B(Depth - 1);
            }
            [Step] public partial record Control
            {
                private IStep<int> Execute() => new Done();
            }
            [Step] public partial record Done
            {
                private Result<int> Execute() => Ok(0);
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        foreach (var step in new[] { "A", "B", "Reader", "Entry", "Control" })
        {
            var plan = Assert.Single(run.Result.GeneratedSources, source =>
                source.HintName == $"Foam.PlanNodes.App.{step}.0.g.cs");
            Assert.Equal(step is "A" or "B" or "Reader",
                plan.SourceText.ToString().Contains("CallRecursive<", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Report_Should_MapThePattern_When_TheHandlerCannotReceiveTheError()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using static Foam.Flow;
            namespace App;
            public record Busy;
            public record Missing;
            public record Absent;
            [Step] public partial record Load(bool Flag)
            {
                private Result<int> Execute() => Flag ? Error(new Busy()) : Error(new Missing());
            }
            [Step] public partial record Run(bool Flag)
            {
                private IStep<int> Execute() => new Load(Flag).OrElse(failure => failure switch { Absent => Ok(0), _ => failure });
            }
            """);

        // act
        var issue = Assert.Single(test.Run().Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static item => item.Id == "CS8121");

        // assert
        Assert.Equal("CS8121", issue.Id);
        Assert.Equal("Steps.cs", issue.Location.GetMappedLineSpan().Path);
        Assert.Contains("Absent", issue.GetMessage());
    }

    [Fact]
    public void Report_Should_NameTheCheckAndUncheckedArm_When_AJoinLosesProof()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using static Foam.Flow;
            namespace App;
            public record Proof;
            public static partial class S
            {
                [Step] public partial record Check([Proves<Proof>] int Value) { private Result<int> Execute() => Ok(Value); }
                [Step] public partial record Read([Requires<Proof>] int Value) { private Result<int> Execute() => Ok(Value); }
            }
            [Step] public partial record Run(int Value, bool Flag)
            {
                private IStep<int> Execute() => (Flag ? S.Check(Value) : Ok(0)).Then(_ => S.Read(Value));
            }
            """);
        test.Add("namespace App; [Foam.Step] public partial record Wrong([Foam.Proves<Proof>] string Value) { private Foam.Result<string> Execute() => Foam.Flow.Ok(Value); }", "Wrong.cs");

        // act
        var issue = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        AssertIssue(
            issue,
            "FOAM401",
            "'S.Read(Value)' requires 'Proof' on input 'Value' with value 'Value'. "
                + "The path 'Ok(0) at line 12' reaches the call without that fact. "
                + "Check the same value before the call using 'App.S.Check': 'global::Foam.Flow.Ok(Value).Do(checkedValue => global::App.S.Check(checkedValue)).Then(checkedValue => S.Read(checkedValue))'. "
                + "Do not assign to the checked name in Execute. A written name carries no facts.",
            "App.S.Check");
        AssertSite(test, Assert.Single(issue.AdditionalLocations), "Steps.cs", "Ok(0)");

        test.Add(
            """
            namespace App;
            public static partial class S
            {
                [Foam.Step] public partial record OtherCheck([Foam.Proves<Proof>] int Value)
                {
                    private Foam.Result<int> Execute() => Foam.Flow.Ok(Value);
                }
            }
            """,
            "OtherCheck.cs");
        var updated = test.Run();
        Assert.Equal(
            "App.S.Check;App.S.OtherCheck",
            Assert.Single(updated.GeneratorDiagnostics).Properties["foam.candidates"]);
        Assert.All(
            updated.Result.TrackedSteps["Foam.Analyze.Root"].SelectMany(static step => step.Outputs),
            static output => Assert.Equal(IncrementalStepRunReason.Cached, output.Reason));
    }

    [Fact]
    public void Report_Should_LinkTheSuccessThatLacksProof_When_AResultPromisesIt()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using static Foam.Flow;
            namespace App;
            public record Proof;
            [Step] public partial record Check(int Value) { [return: Proves<Proof>] private Result<int> Execute() => Ok(Value); }
            [Step] public partial record Run(int Value, bool Flag)
            {
                [return: Ensures<Proof>]
                private IStep<int> Execute() => Flag ? new Check(Value) : Ok(0);
            }
            """);

        // act
        var issue = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        AssertIssue(issue, "FOAM402", "'Run' does not establish 'Proof' on 'the result'. "
            + "The successful path 'Ok(0) at line 9' lacks that fact. Establish 'Proof' on 'the result' before returning success on that path. "
            + "Do not add another Ensures annotation to stand in for a check.", "");
        AssertSite(test, Assert.Single(issue.AdditionalLocations), "Steps.cs", "Ok(0)");
    }

    [Fact]
    public void Report_Should_ShowTheWrapperCall_When_ARequiredScopeIsMissing()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using static Foam.Flow;
            namespace App;
            public static partial class S
            {
                [Step] public partial record Gate(IStep<int> Child) { private IStep<int> Execute() => Child; }
                [Step, Requires<Gate>] public partial record Read { private Result<int> Execute() => Ok(1); }
            }
            [Step] public partial record Run { private IStep<int> Execute() => S.Read(); }
            """);

        // act
        var issue = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        AssertIssue(
            issue,
            "FOAM501",
            "'S.Read()' requires enclosing scope 'Gate'. The path 'around S.Read()' does not enter that scope. "
                + "Place the call inside the required scope: 'global::App.S.Gate(S.Read())'.",
            "App.S.Gate");
        Assert.Equal("global::App.S.Gate(S.Read())", issue.Properties["foam.fix"]);
        Assert.Empty(issue.AdditionalLocations);
    }

    [Fact]
    public void Report_Should_ShowTheTypedProvideCall_When_AResourceIsMissing()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using Mocha.Mediator;
            using static Foam.Flow;
            namespace App;
            public record Lease;
            [Step] public partial record Read { private Result<int> Execute([Scoped] Lease lease) => Ok(1); }
            [Step] public partial record Run(Lease Lease) : IQuery<int> { private IStep<int> Execute() => new Read(); }
            """, withMocha: true);

        // act
        var issue = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        AssertIssue(
            issue,
            "FOAM502",
            "'Read' requires scoped resource 'Lease'. The region 'around new Read()' supplies 'none'. "
                + "Supply the resource inside 'Run.Execute': 'Flow.Provide(new Read(), this.Lease)'. "
                + "Do not supply it only to a sibling branch.",
            "");
        Assert.Equal("Flow.Provide(new Read(), this.Lease)", issue.Properties["foam.fix"]);
        Assert.Empty(issue.AdditionalLocations);
    }

    private static string Composition(string step, string next)
        => $$"""
            using Foam;
            namespace App;
            [Step] public partial record {{step}} { private IStep<int> Execute() => new {{next}}(); }
            """;

    private static void AssertIssue(Diagnostic issue, string id, string message, string candidates)
    {
        Assert.Equal(id, issue.Id);
        Assert.Equal(message + DiagnosticMessages.Docs(id), issue.GetMessage());
        Assert.Equal(candidates, issue.Properties["foam.candidates"]);
    }

    private static void AssertSite(CompilationTest test, Location site, string path, string text)
    {
        Assert.Equal(path, site.GetLineSpan().Path);
        var source = test.Compilation.SyntaxTrees.Single(tree => tree.FilePath == path).GetText();
        Assert.Equal(source.ToString().IndexOf(text, StringComparison.Ordinal), site.SourceSpan.Start);
        Assert.Equal(text, source.ToString(site.SourceSpan));
    }
}
