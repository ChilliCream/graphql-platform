using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class StepGroupScopeTests
{
    private const string Header = """
        using Foam;
        using static Foam.Flow;
        namespace Shop;

        """;

    private const string Steps = """
        public sealed class WriteScope;
        public sealed class OuterScope;

        OUTER
        public static partial class Clients
        {
            INNER
            public static partial class Write
            {
                [Step] OWN
                public sealed partial record Delete(int Id) { private int Execute() => Id; }

                [Step]
                public sealed partial record DeleteAgain(int Id)
                {
                    private IStep<int> Execute() => new Delete(Id);
                }
            }
        }

        """;

    [Theory]
    [InlineData("", "[Requires<WriteScope>]", "new Clients.Write.Delete(Id)", "FOAM501")]
    [InlineData("[Requires<WriteScope>]", "", "new Clients.Write.Delete(Id)", "FOAM501")]
    [InlineData("", "[Requires<WriteScope>]", "Provide(new Clients.Write.Delete(Id), new WriteScope())", null)]
    [InlineData("", "[Requires<WriteScope>]", "new Clients.Write.DeleteAgain(Id)", "FOAM501")]
    [InlineData("", "[Requires<WriteScope>]", "Provide(new Clients.Write.DeleteAgain(Id), new WriteScope())", null)]
    public void Link_Should_CheckGroupScope_When_ACompositionConstructsTheStep(
        string outer,
        string inner,
        string body,
        string? expected)
    {
        // arrange
        var test = new CompilationTest(
            Source(outer, inner)
                + $$"""
                [Step] public sealed partial record Run(int Id)
                {
                    private IStep<int> Execute() => {{body}};
                }
                """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(expected is null ? [] : [expected], run.GeneratorDiagnostics.Select(issue => issue.Id));
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(issue => issue.Severity == DiagnosticSeverity.Error));
    }

    [Theory]
    [InlineData(false, false, false, "Clients.Write.Delete(Id)", "FOAM501")]
    [InlineData(false, false, false, "Provide(Clients.Write.Delete(Id), new WriteScope())", null)]
    [InlineData(true, false, false, "Clients.Write.Delete(Id)", "FOAM501")]
    [InlineData(true, true, false, "Clients.Write.Delete(Id)", "FOAM501")]
    [InlineData(false, false, true, "Clients.Write.DeleteAgain(Id)", "FOAM501")]
    [InlineData(false, false, true, "Provide(Clients.Write.DeleteAgain(Id), new WriteScope())", null)]
    public void Link_Should_CheckGroupScope_When_ACompositionCallsTheFactory(
        bool outer,
        bool own,
        bool groupedCaller,
        string body,
        string? expected)
    {
        // arrange
        const string requires = "[Requires<WriteScope>]";
        var source = Source(outer ? requires : "", outer ? "" : requires, own ? requires : "");
        if (groupedCaller)
        {
            source = source.Replace("new Delete(Id)", "Clients.Write.Delete(Id)", StringComparison.Ordinal);
        }

        var test = new CompilationTest(
            source
                + $$"""
                [Step] public sealed partial record Run(int Id)
                {
                    private IStep<int> Execute() => {{body}};
                }
                """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(expected is null ? [] : [expected], run.GeneratorDiagnostics.Select(issue => issue.Id));
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(issue => issue.Severity == DiagnosticSeverity.Error));
    }

    [Theory]
    [InlineData("Clients.Run(1)", 1)]
    [InlineData("Clients.Delete(1).Then(_ => Clients.Archive(1))", 2)]
    public void Link_Should_RequireThePrivateGroupScope_When_ACompositionCallsItsSteps(string body, int missing)
    {
        // arrange
        var test = new CompilationTest(
            Header
                + $$"""
                [Requires<Hidden>]
                public static partial class Clients
                {
                    private sealed class Hidden;
                    [Step] public sealed partial record Delete(int Id) { private int Execute() => Id; }
                    [Step] public sealed partial record Archive(int Id) { private int Execute() => Id; }

                    [Step] public sealed partial record Run(int Id)
                    {
                        private IStep<int> Execute() => new Delete(Id).Then(_ => new Archive(Id));
                    }
                }

                [Step] public sealed partial record Use
                {
                    private IStep<int> Execute() => {{body}};
                }
                """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(Enumerable.Repeat("FOAM501", missing), run.GeneratorDiagnostics.Select(issue => issue.Id));
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(issue => issue.Severity == DiagnosticSeverity.Error));
    }

    [Theory]
    [InlineData("Hidden", "FOAM222")]
    [InlineData("Unknown", "CS0246")]
    public void Generate_Should_ReportAnInvalidGroupScopeOnce_When_MultipleStepsShareIt(string scope, string id)
    {
        // arrange
        var test = new CompilationTest(
            Header
                + $$"""
                [Requires<{{scope}}>]
                public partial class Clients
                {
                    protected sealed class Hidden;
                    [Step] public sealed partial record Delete { private int Execute() => 1; }
                    [Step] public sealed partial record Archive { private int Execute() => 2; }
                }
                """);

        // act
        var run = test.Run();

        // assert
        var diagnostics = run
            .GeneratorDiagnostics.Concat(run.Output.GetDiagnostics(TestContext.Current.CancellationToken))
            .Where(issue => issue.Severity == DiagnosticSeverity.Error)
            .ToArray();
        var issue = Assert.Single(diagnostics);
        Assert.Equal(id, issue.Id);
        var path = issue.Location.GetLineSpan().Path;
        var tree = Assert.Single(run.Input.SyntaxTrees, tree => tree.FilePath == path);
        var text = tree.GetText(TestContext.Current.CancellationToken);
        Assert.Equal(id == "FOAM222" ? $"Requires<{scope}>" : scope, text.ToString(issue.Location.SourceSpan));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_ReportAGroupScope_When_TheApplicationRunsTheStepOnItsOwn(bool reference)
    {
        // arrange
        var source = Source(inner: "[Requires<WriteScope>]");
        const string caller = """
            public static class App
            {
                public static async System.Threading.Tasks.Task Run(IStepExecutor executor)
                    => await executor.ExecuteAsync(new Clients.Write.Delete(1));
            }
            """;
        var test = reference
            ? new CompilationTest(
                Header + caller,
                reference: new CompilationTest(source, "Library").Run().EmitReference())
            : new CompilationTest(source + caller);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        var text = issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken);
        Assert.Equal(("FOAM410", "new Clients.Write.Delete(1)"), (issue.Id, text.ToString(issue.Location.SourceSpan)));
    }

    [Fact]
    public void Generate_Should_WriteEachScopeOnce_When_TheStepAndGroupsRepeatIt()
    {
        // arrange
        var run = new CompilationTest(
            Source("[Requires<OuterScope>, Requires<WriteScope>]", "[Requires<WriteScope>]", "[Requires<WriteScope>]")
                + """
                public static class App
                {
                    public static string Explain() => Clients.Write.Delete.Plan.Explain();
                }
                """).Run();
        run.AssertValid();
        using var image = new MemoryStream();
        var emitted = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        image.Position = 0;
        var context = new AssemblyLoadContext(nameof(StepGroupScopeTests), isCollectible: true);

        try
        {
            // act
            var app = context.LoadFromStream(image).GetType("Shop.App", throwOnError: true)!;
            var text = app.GetMethod("Explain")!.Invoke(null, null);

            // assert
            Assert.Equal(
                """
                Clients.Write.Delete(int Id)
                  returns: int
                  needs in scope: WriteScope, OuterScope
                """,
                text);
        }
        finally
        {
            context.Unload();
        }
    }

    private static string Source(string outer = "", string inner = "", string own = "")
        => Header
        + Steps
            .Replace("OUTER", outer, StringComparison.Ordinal)
            .Replace("INNER", inner, StringComparison.Ordinal)
            .Replace("OWN", own, StringComparison.Ordinal);
}
