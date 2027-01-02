using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed partial class ReferencedConditionIdentityTests
{
    private const string Imports = """
        using Foam;
        using static Foam.Flow;

        """;

    [Theory]
    [InlineData("compilation", "", "FOAM201")]
    [InlineData("image", "", "FOAM201")]
    [InlineData("reference", "", "FOAM201")]
    [InlineData("compilation", "remote", "FOAM403")]
    [InlineData("image", "remote,global", "FOAM201")]
    public void Link_Should_RejectTheProof_When_TheApplicationConditionShadowsTheLibraryCondition(
        string referenceKind,
        string aliases,
        string expected)
    {
        // arrange
        var library = Library(
            """
            namespace Lib;
            public sealed class May;
            [Step] public sealed partial record Save([Requires<May>] int Id)
            {
                private int Execute() => Id;
            }
            """);
        var prefix = aliases.Length == 0 ? "" : "remote::";
        var test = Consumer(
            library,
            referenceKind,
            aliases,
            $$"""
            namespace Lib { public sealed class May; }
            namespace App
            {
                [Step] public sealed partial record Check([Proves<Lib.May>] int Id)
                {
                    private Result<Unit> Execute() => Ok();
                }
                [Step] public sealed partial record Run(int Id)
                {
                    private IStep<int> Execute() => new Check(Id).Then(_ => new {{prefix}}Lib.Save(Id));
                }
            }
            """);

        // act
        var run = test.Run();

        // assert
        AssertRejected(run, expected);
    }

    [Theory]
    [InlineData("compilation", false)]
    [InlineData("image", false)]
    [InlineData("reference", false)]
    [InlineData("reference", true)]
    public void Link_Should_RejectTheScope_When_TheApplicationSuppliesADifferentType(
        string referenceKind,
        bool onRecord)
    {
        // arrange
        var requirement = "[Requires<WriteScope>]";
        var library = Library(
            $$"""
            namespace Lib;
            public sealed class WriteScope;
            {{(onRecord ? "" : requirement)}}
            public static partial class Group
            {
                [Step] {{(onRecord ? requirement : "")}} public sealed partial record Save(int Id)
                {
                    private int Execute() => Id;
                }
            }
            """);
        var test = Consumer(
            library,
            referenceKind,
            "",
            """
            namespace Lib { public sealed class WriteScope; }
            namespace App
            {
                [Step] public sealed partial record Run(int Id)
                {
                    private IStep<int> Execute() => Provide(new Lib.Group.Save(Id), new Lib.WriteScope());
                }
            }
            """);

        // act
        var run = test.Run();

        // assert
        AssertRejected(run, "FOAM201");
    }

    [Fact]
    public void Link_Should_RejectTheProof_When_TheLocalStepRequiresTheAliasedLibraryCondition()
    {
        // arrange
        var library = Library("namespace Lib; public sealed class May;");
        var test = Consumer(
            library,
            "reference",
            "remote,global",
            """
            namespace Lib { public sealed class May; }
            namespace App
            {
                [Step] public sealed partial record Check([Proves<Lib.May>] int Id)
                {
                    private Result<Unit> Execute() => Ok();
                }
                [Step] public sealed partial record Save([Requires<remote::Lib.May>] int Id)
                {
                    private int Execute() => Id;
                }
                [Step] public sealed partial record Run(int Id)
                {
                    private IStep<int> Execute() => new Check(Id).Then(_ => new Save(Id));
                }
            }
            """);

        // act
        var run = test.Run();

        // assert
        AssertNameCollision(run, "Lib.May", "Library", "Consumer");
    }

    [Fact]
    public void Link_Should_RejectTheProof_When_TheNamespaceAndTheGroupGiveConditionsTheSameSpelling()
    {
        // arrange
        var library = GroupLibrary("private", "May", friend: false);
        var test = Consumer(
            library,
            "reference",
            "remote,global",
            """
            namespace Lib.Group { public sealed class May; }
            namespace App
            {
                [Step] public sealed partial record Check([Proves<Lib.Group.May>] int Id)
                {
                    private Result<Unit> Execute() => Ok();
                }
                [Step] public sealed partial record Run(int Id)
                {
                    private IStep<int> Execute() => new Check(Id).Then(_ => new remote::Lib.Group.Save(Id));
                }
            }
            """);

        // act
        var run = test.Run();

        // assert
        AssertRejected(run, "FOAM201");
    }

    [Fact]
    public void Link_Should_RejectTheScope_When_TheApplicationProvidesTheAliasedLibraryType()
    {
        // arrange
        var library = Library("namespace Lib; public sealed class WriteScope;");
        var test = Consumer(
            library,
            "reference",
            "remote,global",
            """
            namespace Lib { public sealed class WriteScope; }
            namespace App
            {
                [Requires<Lib.WriteScope>]
                public static partial class Group
                {
                    [Step] public sealed partial record Save(int Id)
                    {
                        private int Execute() => Id;
                    }
                }
                [Step] public sealed partial record Run(int Id)
                {
                    private IStep<int> Execute() => Provide(new Group.Save(Id), new remote::Lib.WriteScope());
                }
            }
            """);

        // act
        var run = test.Run();

        // assert
        AssertRejected(run, "FOAM201");
    }

    [Fact]
    public void Link_Should_RejectTheScope_When_TheImportedWrapperSuppliesADifferentType()
    {
        // arrange
        var library = Library(
            """
            namespace Lib;
            public sealed class WriteScope;
            [Step] public sealed partial record Wrap<T>(IStep<T> Next)
            {
                private IStep<T> Execute() => Provide(Next, new WriteScope());
            }
            """);
        var test = Consumer(
            library,
            "reference",
            "remote,global",
            """
            namespace Lib { public sealed class WriteScope; }
            namespace App
            {
                [Step, Requires<Lib.WriteScope>]
                public sealed partial record Save(int Id)
                {
                    private int Execute() => Id;
                }
                [Step] public sealed partial record Run(int Id)
                {
                    private IStep<int> Execute() => new remote::Lib.Wrap<int>(new Save(Id));
                }
            }
            """);

        // act
        var run = test.Run();

        // assert
        AssertRejected(run, "FOAM201");
    }

    [Fact]
    public async Task Link_Should_RunTheLibraryStep_When_TheCallerProvidesTheLibraryScope()
    {
        // arrange
        var library = Library(
            """
            namespace Lib;
            public sealed class WriteScope;
            [Requires<WriteScope>]
            public static partial class Group
            {
                [Step] public sealed partial record Save(int Id)
                {
                    private int Execute() => Id;
                }
            }
            """);
        var test = Consumer(
            library,
            "reference",
            "remote,global",
            Application("Provide(new remote::Lib.Group.Save(Id), new remote::Lib.WriteScope())"));

        // act
        var run = test.Run();
        var value = await ExecuteAsync(run, "App.Probe", library);

        // assert
        run.AssertValid();
        Assert.Equal(7, value);
    }

    [Theory]
    [InlineData("compilation", "private", "May", "local-input", "FOAM201")]
    [InlineData("reference", "private", "May", "local-bool", "FOAM201")]
    [InlineData("image", "private", "May", "local-name", "FOAM201")]
    [InlineData("image", "private", "May", "library-input", "FOAM201")]
    [InlineData("image", "private", "May", "library-answer", "FOAM201")]
    [InlineData("compilation", "private", "May", "library-result", "FOAM201")]
    [InlineData("reference", "private", "May", "library-bool", "FOAM401")]
    [InlineData("compilation", "internal", "May", "local-input", "FOAM201")]
    [InlineData("reference", "internal", "May", "local-input", "FOAM201", true)]
    [InlineData("image", "public", "May<int>", "local-input", "FOAM201")]
    [InlineData("reference", "public", "May<int>", "library-ensures", "FOAM201")]
    public void Link_Should_RejectTheProof_When_TheGroupedConditionsHaveTheSameName(
        string referenceKind,
        string accessibility,
        string fact,
        string proof,
        string expected,
        bool friend = false)
    {
        // arrange
        var library = GroupLibrary(accessibility, fact, friend);
        var call = proof switch
        {
            "local-input" => "new Check(Id).Then(_ => new remote::Lib.Group.Save(Id))",
            "local-bool" => "CanSave(Id) ? (IStep<int>)new remote::Lib.Group.Save(Id) : Ok(0)",
            "local-name" => "new remote::Lib.Group.CheckType<May>(Id).Then(_ => new remote::Lib.Group.Save(Id))",
            "library-input" => "new remote::Lib.Group.Check(Id).Then(_ => new Save(Id))",
            "library-answer" => "new remote::Lib.Group.Ask(Id).Then(yes => yes ? (IStep<int>)new Save(Id) : Ok(0))",
            "library-result" => "new remote::Lib.Group.Get(Id).Then(id => new Save(id))",
            "library-bool" => "remote::Lib.Group.CanSave(Id) ? (IStep<int>)new Save(Id) : Ok(0)",
            _ => "new remote::Lib.Group.GetChecked(Id).Then(id => new Save(id))"
        };
        var test = Consumer(library, referenceKind, "remote,global", GroupConsumer(fact, call));

        // act
        var run = test.Run();

        // assert
        AssertRejected(run, expected, "Lib.Group.Run");
    }

    [Theory]
    [InlineData("compilation", "new Check(Id).Then(_ => new Save(Id))")]
    [InlineData("reference", "CanSave(Id) ? (IStep<int>)new Save(Id) : Ok(0)")]
    public async Task Link_Should_RunTheOwnStep_When_TheApplicationUsesItsOwnCondition(
        string referenceKind,
        string body)
    {
        // arrange
        var library = GroupLibrary("private", "May", friend: false);
        var test = Consumer(library, referenceKind, "remote,global", GroupConsumer("May", body));

        // act
        var run = test.Run();
        var value = await ExecuteAsync(run, "Lib.Probe", library);

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Equal(7, value);
    }

    [Theory]
    [InlineData("compilation")]
    [InlineData("image")]
    [InlineData("reference")]
    public void Link_Should_RejectAnImportedCall_When_ItsOwnCheckUsesAnAmbiguousCondition(string referenceKind)
    {
        // arrange
        var library = GroupLibrary("private", "May", friend: false);
        var test = Consumer(
            library,
            referenceKind,
            "remote,global",
            GroupConsumer("May", "new remote::Lib.Group.Check(Id).Then(_ => new remote::Lib.Group.Save(Id))"));

        // act
        var run = test.Run();

        // assert
        AssertRejected(run, "FOAM201", "Lib.Group.Run");
    }

    [Theory]
    [InlineData("reference", "private", "May", "remote,global")]
    [InlineData("image", "public", "May<int>", "")]
    [InlineData("compilation", "internal", "May", "")]
    public async Task Link_Should_RunTheLibraryStep_When_TheLibraryEstablishesItsOwnCondition(
        string referenceKind,
        string accessibility,
        string fact,
        string aliases)
    {
        // arrange
        var library = GroupLibrary(accessibility, fact, friend: accessibility == "internal");
        var prefix = aliases.Length == 0 ? "" : "remote::";
        var body = $"new {prefix}Lib.Group.Check(Id).Then(_ => new {prefix}Lib.Group.Save(Id))";
        var test = Consumer(library, referenceKind, aliases, Application(body));

        // act
        var run = test.Run();
        var value = await ExecuteAsync(run, "App.Probe", library);

        // assert
        run.AssertValid();
        Assert.Equal(7, value);
    }

    [Fact]
    public async Task Link_Should_RunTheLibraryStep_When_OnlyTheGroupNameCollides()
    {
        // arrange
        var library = GroupLibrary("private", "May", friend: false);
        var test = Consumer(
            library,
            "reference",
            "remote,global",
            GroupConsumer("OtherMay", "new remote::Lib.Group.Check(Id).Then(_ => new remote::Lib.Group.Save(Id))"));

        // act
        var run = test.Run();
        var value = await ExecuteAsync(run, "Lib.Probe", library);

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Equal(7, value);
    }

    [Theory]
    [InlineData("compilation", "public", "May<int>")]
    [InlineData("image", "private", "May")]
    [InlineData("reference", "private", "May")]
    public void Link_Should_RejectTheProof_When_TwoLibrariesShareAGlobalConditionName(
        string referenceKind,
        string accessibility,
        string fact)
    {
        // arrange
        var first = GroupLibrary(accessibility, fact, friend: false);
        var second = GroupLibrary(accessibility, fact, friend: false, "OtherLibrary");
        var test = Consumer(
            first,
            referenceKind,
            "remote,global",
            Application("new remote::Lib.Group.Check(Id).Then(_ => new other::Lib.Group.Save(Id))"),
            "extern alias other;\n");
        test.AddReference(Reference(second, referenceKind, "other,global"));

        // act
        var run = test.Run();

        // assert
        AssertRejected(run, "FOAM201");
    }

    [Theory]
    [InlineData("compilation")]
    [InlineData("image")]
    [InlineData("reference")]
    public async Task Link_Should_DistinguishSameNamedConditions_When_TheLibrariesUseDifferentAliases(
        string referenceKind)
    {
        // arrange
        var first = GroupLibrary("public", "May<int>", friend: false);
        var second = GroupLibrary("public", "May<int>", friend: false, "OtherLibrary");
        var test = Consumer(
            first,
            referenceKind,
            "remote",
            Application("new remote::Lib.Group.Check(Id).Then(_ => new remote::Lib.Group.Save(Id))"),
            "extern alias other;\n");
        test.AddReference(Reference(second, referenceKind, "other"));
        var wrong = Consumer(
            first,
            referenceKind,
            "remote",
            Application("new remote::Lib.Group.Check(Id).Then(_ => new other::Lib.Group.Save(Id))"),
            "extern alias other;\n");
        wrong.AddReference(Reference(second, referenceKind, "other"));

        // act
        var valid = test.Run();
        var invalid = wrong.Run();
        var value = await ExecuteAsync(valid, "App.Probe", first, second);

        // assert
        valid.AssertValid();
        Assert.Equal(7, value);
        AssertRejected(invalid, "FOAM401");
    }

    private static RunResult GroupLibrary(string accessibility, string fact, bool friend, string name = "Library")
        => Library(
            $$"""
            {{(friend ? "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Consumer\")]" : "")}}
            namespace Lib;
            public static partial class Group
            {
                {{accessibility}} sealed class {{ConditionDeclaration(fact)}};
                public static bool CanSave([Proves<{{fact}}>] int id) => id > 0;
                [Step] public sealed partial record Check([Proves<{{fact}}>] int Id)
                {
                    private Result<Unit> Execute() => Ok();
                }
                [Step] public sealed partial record Ask([Proves<{{fact}}>(When = true)] int Id)
                {
                    private bool Execute() => Id > 0;
                }
                [Step] public sealed partial record CheckType<T>([Proves(nameof(T))] int Id)
                {
                    private Result<Unit> Execute() => Ok();
                }
                [Step] public sealed partial record Get(int Id)
                {
                    [return: Proves<{{fact}}>]
                    private int Execute() => Id;
                }
                [Step] public sealed partial record Save([Requires<{{fact}}>] int Id)
                {
                    private int Execute() => Id;
                }
                [Step] public sealed partial record GetChecked(int Id)
                {
                    [return: Ensures<{{fact}}>]
                    private IStep<int> Execute() => new Get(Id);
                }
            }
            """,
            name);

    private static string GroupConsumer(string fact, string body)
        => $$"""
            namespace Lib;
            public static partial class Group
            {
                private sealed class {{ConditionDeclaration(fact)}};
                public static bool CanSave([Proves<{{fact}}>] int id) => id > 0;
                [Step] public sealed partial record Check([Proves<{{fact}}>] int Id)
                {
                    private Result<Unit> Execute() => Ok();
                }
                [Step] public sealed partial record Save([Requires<{{fact}}>] int Id)
                {
                    private int Execute() => Id;
                }
                [Step] public sealed partial record Run(int Id)
                {
                    private IStep<int> Execute() => {{body}};
                }
            }
            public static class Probe
            {
                public static async System.Threading.Tasks.Task<int> RunAsync()
                    => (await new StepExecutor().ExecuteAsync(new Group.Run(7))).Value;
            }
            """;

    private static string Application(string body)
        => $$"""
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
            """;

    private static string ConditionDeclaration(string fact) => fact == "May<int>" ? "May<T>" : fact;

    private static async Task<int> ExecuteAsync(RunResult run, string probe, params RunResult[] libraries)
    {
        var context = new AssemblyLoadContext(nameof(ReferencedConditionIdentityTests), isCollectible: true);
        try
        {
            foreach (var library in libraries)
            {
                using var image = new MemoryStream();
                Assert.True(
                    library.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
                image.Position = 0;
                context.LoadFromStream(image);
            }
            using var output = new MemoryStream();
            var result = run.Output.Emit(output, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(result.Success, string.Join('\n', result.Diagnostics));
            output.Position = 0;
            var type = context.LoadFromStream(output).GetType(probe, throwOnError: true)!;
            return await (Task<int>)type.GetMethod("RunAsync")!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }
    }

    private static void AssertRejected(RunResult run, string expected, string composition = "App.Run")
    {
        // These errors prevent the compiler from producing a runnable assembly, even when it emits plan source.
        Assert.Contains(
            run.GeneratorDiagnostics,
            issue => issue.Id == expected && issue.Severity == DiagnosticSeverity.Error && !issue.IsSuppressed);
        if (expected == "FOAM201")
        {
            Assert.Empty(
                run.Result.GeneratedSources.Where(source =>
                    source.HintName.StartsWith($"Foam.PlanNodes.{composition}.", StringComparison.Ordinal)
                ));
        }
    }

    private static RunResult Library(string source, string name = "Library")
    {
        var run = new CompilationTest(Imports + source, name, withImplementationOutput: true).Run();
        run.AssertValid();
        return run;
    }

    private static MetadataReference Reference(RunResult library, string kind, string aliases)
    {
        var reference =
            kind == "compilation" ? library.Output.ToMetadataReference() : library.EmitReference(kind == "reference");
        return aliases.Length == 0 ? reference : reference.WithAliases(aliases.Split(','));
    }

    private static CompilationTest Consumer(
        RunResult library,
        string kind,
        string aliases,
        string source,
        string additionalAlias = "")
        => new(
            (aliases.Length == 0 ? "" : "extern alias remote;\n") + additionalAlias + Imports + source,
            reference: Reference(library, kind, aliases),
            withImplementationOutput: true);
}
