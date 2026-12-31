using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class ReferencedScopeTests
{
    private const string Header = """
        using Foam;
        using static Foam.Flow;

        """;

    private const string Wrapper = """
        [Step] public sealed partial record InT(IStep<int> Next)
        {
            private IStep<int> Execute() => Next;
        }
        """;

    [Theory]
    [InlineData("compilation")]
    [InlineData("reference")]
    [InlineData("image")]
    public void Link_Should_RejectTheCall_When_TheWrapperOnlySharesTheNameOfTheLocalScope(string referenceKind)
    {
        // arrange
        var library = Library("Library");
        var test = Caller(
            Reference(library, referenceKind).WithAliases(["a"]),
            "extern alias a;\n",
            "new a::Lib.InT(new OwnInside(Id))");
        test.Add(Header + "namespace Lib;\n" + Wrapper, "Wrapper.cs");
        test.Add(
            Header
                + """
                namespace App;
                [Step, Requires<Lib.InT>] public sealed partial record OwnInside(int Id)
                {
                    private int Execute() => Id;
                }
                """,
            "OwnInside.cs");

        // act
        var run = test.Run();

        // assert
        AssertMissingScope(run);
    }

    [Theory]
    [InlineData("compilation")]
    [InlineData("reference")]
    [InlineData("image")]
    public void Link_Should_RejectTheCall_When_TheWrapperBelongsToADifferentLibraryThanTheScope(string referenceKind)
    {
        // arrange
        var first = Library("Library");
        var second = Library("OtherLibrary");
        var test = Caller(
            Reference(first, referenceKind).WithAliases(["a", "global"]),
            "extern alias a;\nextern alias b;\n",
            "new b::Lib.InT(new a::Lib.Inside(Id))");
        test.AddReference(Reference(second, referenceKind).WithAliases(["b"]));

        // act
        var run = test.Run();

        // assert
        AssertMissingScope(run);
    }

    [Theory]
    [InlineData("compilation", "a", false)]
    [InlineData("reference", "a", false)]
    [InlineData("image", "a", false)]
    [InlineData("compilation", "a,b", false)]
    [InlineData("reference", "a,b", false)]
    [InlineData("image", "a", true)]
    [InlineData("compilation", "", false)]
    [InlineData("reference", "", true)]
    public async Task Link_Should_RunTheChild_When_TheWrapperOpensTheSameScope(
        string referenceKind,
        string aliases,
        bool grouped)
    {
        // arrange
        var library = Library("Library", grouped);
        var reference = Reference(library, referenceKind);
        var aliasList = aliases.Length == 0 ? [] : aliases.Split(',');
        var declaration = string.Concat(aliasList.Select(static alias => $"extern alias {alias};\n"));
        var space = grouped ? "Lib.Group" : "Lib";
        var wrapper = aliasList.Length == 0 ? space : $"{aliasList[^1]}::{space}";
        var child = aliasList.Length == 0 ? space : $"a::{space}";
        var test = Caller(reference.WithAliases(aliasList), declaration, $"new {wrapper}.InT(new {child}.Inside(Id))");

        // act
        var run = test.Run();
        run.AssertValid();
        var value = await ExecuteAsync(run, library);

        // assert
        Assert.Equal(7, value);
    }

    private static void AssertMissingScope(RunResult run)
    {
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal(("FOAM501", DiagnosticSeverity.Error, false), (issue.Id, issue.Severity, issue.IsSuppressed));
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity == DiagnosticSeverity.Error));
    }

    private static RunResult Library(string name, bool grouped = false)
    {
        const string child = """
            [Step, Requires<InT>] public sealed partial record Inside(int Id)
            {
                private int Execute() => Id;
            }
            """;
        var steps = Wrapper + "\n" + child;
        var run = new CompilationTest(
            Header + "namespace Lib;\n" + (grouped ? "public static partial class Group {\n" + steps + "\n}" : steps),
            name,
            withImplementationOutput: true).Run();
        run.AssertValid();
        return run;
    }

    private static MetadataReference Reference(RunResult library, string kind)
        => kind == "compilation" ? library.Output.ToMetadataReference() : library.EmitReference(kind == "reference");

    private static CompilationTest Caller(MetadataReference reference, string aliases, string body)
        => new(
            aliases
                + Header
                + $$"""
                namespace App;
                [Step] public sealed partial record Run(int Id)
                {
                    private IStep<int> Execute() => {{body}};
                }
                public static class Probe
                {
                    public static async System.Threading.Tasks.Task<int> RunAsync()
                        => (await new StepExecutor().ExecuteAsync(new Run(7))).Value;
                }
                """,
            reference: reference,
            withImplementationOutput: true);

    private static async Task<int> ExecuteAsync(RunResult run, RunResult library)
    {
        var context = new AssemblyLoadContext(nameof(ReferencedScopeTests), isCollectible: true);
        try
        {
            Load(library, context);
            var probe = Load(run, context).GetType("App.Probe", throwOnError: true)!;
            return await (Task<int>)probe.GetMethod("RunAsync")!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }
    }

    private static Assembly Load(RunResult run, AssemblyLoadContext context)
    {
        using var image = new MemoryStream();
        var result = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join('\n', result.Diagnostics));
        image.Position = 0;
        return context.LoadFromStream(image);
    }
}
