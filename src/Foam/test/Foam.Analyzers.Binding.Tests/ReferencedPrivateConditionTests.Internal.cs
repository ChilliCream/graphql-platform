using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed partial class ReferencedPrivateConditionTests
{
    private const string InternalImports = """
        using Foam;
        using static Foam.Flow;

        """;

    [Theory]
    [InlineData("compilation", false, false, "Hidden")]
    [InlineData("reference", false, false, "Hidden")]
    [InlineData("image", false, false, "Hidden")]
    [InlineData("compilation", true, false, "Hidden")]
    [InlineData("reference", true, false, "Hidden")]
    [InlineData("image", true, false, "Hidden")]
    [InlineData("compilation", false, true, "Hidden")]
    [InlineData("reference", true, true, "Hidden")]
    [InlineData("image", false, false, "Condition<Hidden>")]
    [InlineData("reference", true, false, "HiddenGeneric<int>")]
    public async Task Link_Should_RunTheLibraryStep_When_TheLibraryCheckProvesAnInternalCondition(
        string referenceKind,
        bool grouped,
        bool friend,
        string fact)
    {
        // arrange
        var library = InternalLibrary(grouped, friend, fact);
        var prefix = grouped ? "Lib.StepsGroup." : "Lib.";
        var run = InternalConsumer(library, referenceKind, $"new {prefix}Check(Id).Then(_ => new {prefix}Save(Id))");

        // act
        var compiled = run.Run();
        compiled.AssertValid();
        var value = await ExecuteInternalAsync(library, compiled);

        // assert
        Assert.Equal(7, value);
        if (!friend)
        {
            AssertNoHiddenType(compiled);
        }
    }

    [Theory]
    [InlineData("compilation", false)]
    [InlineData("reference", false)]
    [InlineData("image", false)]
    [InlineData("reference", true)]
    public async Task Link_Should_RunTheLibraryStep_When_TheLibraryWrapperProvidesItsInternalScope(
        string referenceKind,
        bool friend)
    {
        // arrange
        var library = InternalLibrary(grouped: true, friend, "Hidden");
        const string body = "new Lib.StepsGroup.InScope<int>(new Lib.StepsGroup.SaveScoped(Id))";
        var test = InternalConsumer(library, referenceKind, body);

        // act
        var run = test.Run();
        run.AssertValid();
        var value = await ExecuteInternalAsync(library, run);

        // assert
        Assert.Equal(7, value);
        if (!friend)
        {
            AssertNoHiddenType(run);
        }
    }

    [Theory]
    [InlineData("new Lib.Find(Id).Then(id => new Lib.Save(id))")]
    [InlineData("new Lib.Ask(Id).Then(yes => yes ? (IStep<int>)new Lib.Save(Id) : Ok(0))")]
    public async Task Link_Should_RunTheLibraryStep_When_TheResultCarriesItsInternalProof(string body)
    {
        // arrange
        var library = InternalLibrary(grouped: false, friend: false, "Condition<Hidden>");
        var test = InternalConsumer(library, "reference", body);

        // act
        var run = test.Run();
        run.AssertValid();
        var value = await ExecuteInternalAsync(library, run);

        // assert
        Assert.Equal(7, value);
        AssertNoHiddenType(run);
    }

    [Theory]
    [InlineData("compilation", "new Lib.Save(Id)")]
    [InlineData("reference", "new Lib.Check(Id + 1).Then(_ => new Lib.Save(Id))")]
    [InlineData("image", "new Lib.Ask(Id).Then(yes => !yes ? (IStep<int>)new Lib.Save(Id) : Ok(0))")]
    [InlineData("reference", "new Forward(Id).Then(_ => new Lib.Save(Id))")]
    [InlineData("image", "new ForwardResult(Id).Then(id => new Lib.Save(id))")]
    public void Link_Should_RequireAProof_When_TheInternalConditionDoesNotHoldForTheCall(
        string referenceKind,
        string body)
    {
        // arrange
        var library = InternalLibrary(grouped: false, friend: false, "Hidden");
        var test = InternalConsumer(library, referenceKind, body);
        test.Add(
            InternalImports
                + """
                namespace App;
                [Step] public sealed partial record Forward(int Id)
                {
                    private IStep<Unit> Execute() => new Lib.Check(Id);
                }
                [Step] public sealed partial record ForwardResult(int Id)
                {
                    private IStep<int> Execute() => new Lib.Find(Id);
                }
                """,
            "Forward.cs");

        // act
        var run = test.Run();

        // assert
        AssertInternalRejection(run, "FOAM401");
        AssertNoHiddenType(run);
    }

    [Theory]
    [InlineData("compilation", false)]
    [InlineData("reference", true)]
    [InlineData("image", true)]
    public void Link_Should_RejectAProof_When_TheInternalConditionOnlySharesItsName(
        string referenceKind,
        bool thirdAssembly)
    {
        // arrange
        var library = InternalLibrary(grouped: false, friend: false, "Hidden");
        const string mark = """
            namespace Lib;
            internal sealed class Hidden;
            [Step] public sealed partial record Mark([Proves<Hidden>] int Id)
            {
                private Result<Unit> Execute() => Ok();
            }
            """;
        var test = InternalConsumer(library, referenceKind, "new Lib.Mark(Id).Then(_ => new Lib.Save(Id))");
        if (thirdAssembly)
        {
            var other = new CompilationTest(InternalImports + mark, "Checks", withImplementationOutput: true).Run();
            other.AssertValid();
            test.AddReference(InternalReference(other, referenceKind));
        }
        else
        {
            test.Add(InternalImports + mark, "Mark.cs");
        }

        // act
        var run = test.Run();

        // assert
        AssertInternalRejection(run, "FOAM201");
    }

    [Fact]
    public void Link_Should_RejectAProof_When_TheApplicationWritesThePrivateConditionName()
    {
        // arrange
        var library = InternalLibrary(grouped: false, friend: false, "Hidden");
        var test = InternalConsumer(library, "reference", "new Mark(Id).Then(_ => new Lib.Save(Id))");
        test.Add(
            InternalImports
                + """
                namespace App;
                [Step] public sealed partial record Mark([Proves("private:Lib.Hidden")] int Id)
                {
                    private Result<Unit> Execute() => Ok();
                }
                """,
            "Mark.cs");

        // act
        var run = test.Run();

        // assert
        AssertInternalRejection(run, "FOAM406");
    }

    [Theory]
    [InlineData("App", "Proxy")]
    [InlineData("Shop.Api", "Proxy")]
    [InlineData("", "Shop")]
    public void Link_Should_RejectTheScope_When_AnApplicationWrapperCannotExportAnInternalSupply(
        string callerNamespace,
        string wrapperName)
    {
        // arrange
        var library = InternalLibrary(grouped: true, friend: false, "Hidden", "Shop");
        var body = $"new {wrapperName}<int>(new Lib.StepsGroup.SaveScoped(Id))";
        var test = InternalConsumer(library, "reference", body, callerNamespace);
        test.Add(
            InternalImports
                + $$"""
                {{(callerNamespace.Length == 0 ? "" : $"namespace {callerNamespace};")}}
                [Step] public sealed partial record {{wrapperName}}<T>(IStep<T> Next)
                {
                    private IStep<T> Execute() => new Lib.StepsGroup.InScope<T>(Next);
                }
                """,
            "Proxy.cs");

        // act
        var run = test.Run();

        // assert
        AssertInternalRejection(run, "FOAM501");
        AssertNoHiddenType(run);
    }

    [Fact]
    public void Link_Should_RejectTheScope_When_TheApplicationSuppliesASameNamedType()
    {
        // arrange
        var library = InternalLibrary(grouped: true, friend: false, "Hidden");
        var test = InternalConsumer(
            library,
            "image",
            "Provide(new Lib.StepsGroup.SaveScoped(Id), new Lib.HiddenScope())");
        test.Add("namespace Lib; internal sealed class HiddenScope;", "Scope.cs");

        // act
        var run = test.Run();

        // assert
        AssertInternalRejection(run, "FOAM201");
    }

    [Fact]
    public void Link_Should_ReportAFoamError_When_AnImportedLeafConsumesAnInaccessibleScopedResource()
    {
        // arrange
        var library = InternalLibrary(grouped: true, friend: false, "Hidden");
        var test = InternalConsumer(
            library,
            "reference",
            "new Lib.StepsGroup.InScope<int>(new Lib.StepsGroup.ReadScoped(Id))");

        // act
        var run = test.Run();

        // assert
        AssertInternalRejection(run, "FOAM201");
        AssertNoHiddenType(run);
    }

    [Theory]
    [InlineData("Shop.Api", "Run", "new Lib.StepsGroup.Check(Id).Then(_ => new Lib.StepsGroup.Save(Id))")]
    [InlineData("Shop.Api", "Run", "new Lib.StepsGroup.InScope<int>(new Lib.StepsGroup.SaveScoped(Id))")]
    [InlineData("", "Shop", "new Lib.StepsGroup.Check(Id).Then(_ => new Lib.StepsGroup.Save(Id))")]
    [InlineData("", "Shop", "new Lib.StepsGroup.InScope<int>(new Lib.StepsGroup.SaveScoped(Id))")]
    public async Task Link_Should_RunWithoutExposingHiddenTypes_When_TheLibraryNameMatchesTheCallerPath(
        string callerNamespace,
        string callerName,
        string body)
    {
        // arrange
        var library = InternalLibrary(grouped: true, friend: false, "Hidden", "Shop");
        var test = InternalConsumer(library, "reference", body, callerNamespace, callerName);

        // act
        var run = test.Run();
        run.AssertValid();
        var probe = callerNamespace.Length == 0 ? "Probe" : callerNamespace + ".Probe";
        var value = await ExecuteInternalAsync(library, run, probe);

        // assert
        Assert.Equal(7, value);
        AssertNoHiddenType(run);
    }

    [Theory]
    [InlineData("Shop.Api", "Forward")]
    [InlineData("", "Shop")]
    public void Link_Should_RejectAForwardedInternalProof_When_TheLibraryNameMatchesTheCallerPath(
        string callerNamespace,
        string forwardName)
    {
        // arrange
        var library = InternalLibrary(grouped: true, friend: false, "Hidden", "Shop");
        var body = $"new {forwardName}(Id).Then(_ => new Lib.StepsGroup.Save(Id))";
        var test = InternalConsumer(library, "reference", body, callerNamespace);
        test.Add(
            InternalImports
                + $$"""
                {{(callerNamespace.Length == 0 ? "" : $"namespace {callerNamespace};")}}
                [Step] public sealed partial record {{forwardName}}(int Id)
                {
                    private IStep<Unit> Execute() => new Lib.StepsGroup.Check(Id);
                }
                """,
            "Forward.cs");

        // act
        var run = test.Run();

        // assert
        AssertInternalRejection(run, "FOAM401");
        AssertNoHiddenType(run);
    }

    private static void AssertInternalRejection(RunResult run, string expected)
    {
        Assert.Contains(
            run.GeneratorDiagnostics,
            issue => issue.Id == expected && issue.Severity == DiagnosticSeverity.Error && !issue.IsSuppressed);
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Id == "CS0122"));
    }

    private static RunResult InternalLibrary(bool grouped, bool friend, string fact, string assemblyName = "Library")
    {
        var steps = $$"""
            [Step] public sealed partial record Check([Proves<{{fact}}>] int Id)
            {
                private Result<Unit> Execute() => Ok();
            }
            [Step] public sealed partial record Ask([Proves<{{fact}}>(When = true)] int Id)
            {
                private bool Execute() => Id > 0;
            }
            [Step] public sealed partial record Find(int Id)
            {
                [return: Proves<{{fact}}>]
                private int Execute() => Id;
            }
            [Step] public sealed partial record Save([Requires<{{fact}}>] int Id)
            {
                private int Execute() => Id;
            }
            [Step, Requires<HiddenScope>] public sealed partial record SaveScoped(int Id)
            {
                private int Execute() => Id;
            }
            [Step, Requires<HiddenScope>] public sealed partial record ReadScoped(int Id)
            {
                private int Execute([Scoped] HiddenScope scope) => Id;
            }
            [Step] public sealed partial record InScope<T>(IStep<T> Next)
            {
                private IStep<T> Execute() => Provide(Next, new HiddenScope());
            }
            """;
        var attribute = friend ? "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Consumer\")]" : "";
        var library = new CompilationTest(
            InternalImports
                + $$"""
                {{attribute}}
                namespace Lib;
                internal sealed class Hidden;
                internal sealed class HiddenGeneric<T>;
                internal sealed class HiddenScope;
                public sealed class Condition<T>;
                {{(grouped ? "public static partial class StepsGroup {\n" + steps + "\n}" : steps)}}
                """,
            assemblyName,
            withImplementationOutput: true).Run();
        library.AssertValid();
        return library;
    }

    private static CompilationTest InternalConsumer(
        RunResult library,
        string referenceKind,
        string body,
        string callerNamespace = "App",
        string callerName = "Run")
        => new(
            InternalImports
                + $$"""
                {{(callerNamespace.Length == 0 ? "" : $"namespace {callerNamespace};")}}
                [Step] public sealed partial record {{callerName}}(int Id)
                {
                    private IStep<int> Execute() => {{body}};
                }
                public static class Probe
                {
                    public static async System.Threading.Tasks.Task<int> RunAsync()
                        => (await new StepExecutor().ExecuteAsync(new {{callerName}}(7))).Value;
                }
                """,
            reference: InternalReference(library, referenceKind),
            withImplementationOutput: true);

    private static MetadataReference InternalReference(RunResult library, string kind)
        => kind == "compilation" ? library.Output.ToMetadataReference() : library.EmitReference(kind == "reference");

    private static async Task<int> ExecuteInternalAsync(
        RunResult library,
        RunResult run,
        string probeName = "App.Probe")
    {
        var context = new AssemblyLoadContext(nameof(ReferencedPrivateConditionTests), isCollectible: true);
        try
        {
            Load(library, context);
            var probe = Load(run, context).GetType(probeName, throwOnError: true)!;
            return await (Task<int>)probe.GetMethod("RunAsync")!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }
    }

    private static void AssertNoHiddenType(RunResult run)
        => Assert.DoesNotContain(
            run.Result.GeneratedSources.SelectMany(source =>
                source.SyntaxTree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes().OfType<TypeSyntax>()
            ),
            static type => type.ToString().Contains("Lib.Hidden", StringComparison.Ordinal));
}
