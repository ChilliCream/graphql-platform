using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed partial class OverloadTests
{
    private const string GetByIdModel = """
        namespace Model
        {
            public readonly record struct ProjectId(int Value);
            public readonly record struct InitiativeId(int Value);
        }
        """;

    // Next writes the value, and an extension hides it while the type of the value is unknown.
    private const string Counter = """

        namespace Model
        {
            public struct Counter { private int _count; public int Next() => ++_count; }
            public static class Extensions { public static int Next(this Entity value) => value.Id; }
        }
        """;

    // Describe.Name gives the static type of a value.
    private const string LocalHelpers = """

        namespace App
        {
            public static class Describe
            {
                public static string It(Model.Entity value) => "entity";
                public static string It(Model.Project value) => "project";
                public static string Name<T>(T value) => typeof(T).Name;
            }
            public static partial class S
            {
                [Foam.Step] public sealed partial record Note(string Text)
                {
                    private Foam.Result<string> Execute() => Foam.Flow.Ok(Model.Ran.Add(Text, Text));
                }
                [Foam.Step] public sealed partial record Owned
                {
                    private Foam.Result<string> Execute([Foam.Scoped] Model.Project owner)
                        => Foam.Flow.Ok(Model.Ran.Add("Project", ""));
                }
            }
        }
        """;

    private const string ReferencedHelpers = """

        namespace Library
        {
            public static partial class S
            {
                [Foam.Step] public sealed partial record Show<T>(T Value)
                {
                    private T Execute() => Model.Ran.Add("Show " + typeof(T).Name, Value);
                }
                [Foam.Step] public sealed partial record Tagged<T, U>(Foam.IStep<T> Next, U Tag)
                {
                    private Foam.IStep<T> Execute() => Next;
                }
                [Foam.Step] public sealed partial record Keyed<T>(Model.Entity Key, Foam.IStep<T> Next)
                {
                    private Foam.IStep<T> Execute() => Next;
                }
            }
        }
        """;

    // The first step is local, the others are referenced. Load0 in a body is the call that C# binds to N0.S.Load.
    private static readonly string[] s_specific = ["Project V -> Project", "Entity V -> Entity"];
    private static readonly string[] s_unrelated = ["Project V -> Initiative", "Entity V -> int"];
    private static readonly string[] s_general = ["Entity V -> Entity", "Project V -> Project"];
    private static readonly string[] s_same = ["Project V -> Project", "Entity V -> Project"];
    private static readonly string[] s_separate = ["Project V -> Project", "Initiative V -> Initiative"];
    private static readonly string[] s_threeNamespaces =
    [
        "Project V -> SubProject",
        "Entity V -> Entity",
        "SubProject V -> string"
    ];

    public static TheoryData<string, string, string[]> LocalCalls { get; } =
        new()
        {
            // The values convert to each other, have the same type or have nothing in common.
            {
                "from a in Load0(Project) from b in S.Note(Describe.Name(a)) select b",
                "N0.S.Load, Project",
                s_specific
            },
            { "from a in Load0(Project) from b in S.Note(Describe.Name(a)) select b", "N0.S.Load, Project", s_same },
            {
                "from a in Load0(Project) from b in S.Note(Describe.Name(a)) select b",
                "N0.S.Load, Initiative",
                s_unrelated
            },
            // Only the local step takes the argument.
            {
                "from a in Load0(Project) from b in Load1(Initiative) from c in S.Note(Describe.Name((a, b))) select c",
                "N0.S.Load, N1.S.Load, ValueTuple`2",
                s_separate
            },
            // The local step is the less specific one.
            { "Load0(Entity).Then(a => S.Note(Describe.Name(a)))", "N0.S.Load, Entity", s_general },
            { "Load1(Project).Then(a => S.Note(Describe.Name(a)))", "N1.S.Load, Project", s_general },
            // An argument from an earlier call, a let, a lambda parameter or a pattern.
            {
                "from a in Load0(Project) from b in Load0(a) from c in S.Note(Describe.Name(b)) select c",
                "N0.S.Load, N0.S.Load, Project",
                s_specific
            },
            {
                "from a in Load0(Project) let c = a from b in Load0(c) select Describe.Name(b)",
                "N0.S.Load, N0.S.Load",
                s_specific
            },
            { "Load0(Project).Then(a => Load0(a)).Map(b => Describe.Name(b))", "N0.S.Load, N0.S.Load", s_specific },
            {
                "Load0(Project).Then(a => a is { } p ? Load0(p) : Load0(Project)).Map(b => Describe.Name(b))",
                "N0.S.Load, N0.S.Load",
                s_specific
            },
            // The type of an earlier value decides between two referenced steps.
            { "from a in Load0(Project) from b in Load2(a) select b", "N0.S.Load, N2.S.Load", s_threeNamespaces },
            {
                "from a in Load0(Project) let e = (Entity)a from b in Load1(e) from c in S.Note(Describe.Name(b)) select c",
                "N0.S.Load, N1.S.Load, Entity",
                s_threeNamespaces
            },
            // Operations around the call.
            {
                "Flow.WhenAll(Load0(Project), Load1(Entity)).Then((a, b) => S.Note(Describe.Name(a) + Describe.Name(b)))",
                "N0.S.Load, N1.S.Load, ProjectEntity",
                s_specific
            },
            {
                "(Number > 3 ? Load0(Project) : Load0(Sub)).Then(a => S.Note(Describe.It(a)))",
                "N0.S.Load, project",
                s_specific
            },
            {
                "Flow.ForEach(new[] { Project }, p => Load0(p)).Then(all => S.Note(Describe.Name(all[0])))",
                "N0.S.Load, Project",
                s_specific
            },
            {
                "from a in Load0(Project) from b in Flow.ForEach(a, i => S.Note(Describe.Name(i))) select b[0]",
                "N0.S.Load, Project",
                ["Project V -> Project[]", "Entity V -> Entity[]"]
            },
            {
                "Flow.Using(Load0(Project), a => S.Note(Describe.Name(a)))",
                "N0.S.Load, Lease",
                ["Project V -> Lease", "Entity V -> Entity"]
            },
            {
                "S.Deny().Then(x => Load0(Project)).OrElse(error => Load0(Sub)).Then(a => S.Note(Describe.Name(a)))",
                "N0.S.Load, Project",
                s_specific
            },
            // Wrappers of the project and of the referenced project, as a factory and as an extension.
            { "S.Keep(Load0(Project)).Then(a => S.Note(Describe.Name(a)))", "N0.S.Load, Project", s_specific },
            { "Load0(Project).Keep().Then(a => S.Note(Describe.Name(a)))", "N0.S.Load, Project", s_specific },
            {
                "Library.S.Around(Load0(Project)).Then(a => S.Note(Describe.Name(a)))",
                "N0.S.Load, Project",
                s_specific
            },
            { "Load0(Project).Around().Then(a => S.Note(Describe.Name(a)))", "N0.S.Load, Project", s_specific },
            {
                "Library.S.Around(Load0(Project).Map(a => (a, 1))).Then((a, n) => S.Note(Describe.Name(a)))",
                "N0.S.Load, Project",
                s_specific
            },
            // Method groups.
            { "Flow.Ok(Project).Then(Load0).Then(a => S.Note(Describe.Name(a)))", "N0.S.Load, Project", s_specific },
            { "Load0(Project).Then(Load0).Around().Map(a => Describe.Name(a))", "N0.S.Load, N0.S.Load", s_specific },
            // Generic steps.
            {
                "Load0(Text).Then(a => S.Note(Describe.Name(a)))",
                "N0.S.Load`1, String",
                ["<T>T V -> T", "Entity V -> Entity"]
            },
            {
                "Load0(Project).Then(a => S.Note(Describe.Name(a)))",
                "N0.S.Load`1, Project",
                ["<T>T V -> T", "Entity V -> Entity"]
            },
            {
                "Load0<Entity>(Project).Then(a => S.Note(Describe.Name(a)))",
                "N0.S.Load`1, Entity",
                ["<T>T V -> T", "Entity V -> int"]
            },
            {
                "Load0(Project).Then(a => S.Note(Describe.Name(a)))",
                "N0.S.Load, Initiative",
                ["Project V -> Initiative", "<T>T V -> T"]
            },
            {
                "Load1(Entity).Then(a => S.Note(Describe.Name(a)))",
                "N1.S.Load`1, Entity",
                ["Project V -> Initiative", "<T>T V -> T"]
            },
            // Values that C# treats in a special way.
            {
                "from a in Flow.Ok(Project) where Load0(a) select \"\"",
                "N0.S.Load",
                ["Project V -> Unit", "Entity V -> Entity"]
            },
            {
                "Load0(Project).Then(a => S.Note(Describe.Name(a)))",
                "N0.S.Load, Project",
                ["Project V -> Project", "Entity V -> Unit"]
            },
            {
                "Load0(Project).Then(a => S.Note(Describe.Name(a)))",
                "N0.S.Load, Project",
                ["Project V -> Project", "Entity V -> object"]
            },
            {
                "Load0(Project).Then(a => S.Note(Describe.Name(a)))",
                "N0.S.Load, Object",
                ["Project V -> object", "Entity V -> Entity"]
            },
            {
                "Load0(Project).Map(a => a?.Id ?? 0).Then(a => S.Note(Describe.Name(a)))",
                "N0.S.Load, Int32",
                ["Project V -> Project?", "Entity V -> Entity"]
            },
            {
                "Load0(Project).Map(a => a.Item1).Then(a => S.Note(Describe.Name(a)))",
                "N0.S.Load, Project",
                ["Project V -> (Project, int)", "Entity V -> (Entity, int)"]
            },
            // The value is a resource.
            { "Load0(Project).Then(a => Flow.Provide(S.Owned(), a))", "N0.S.Load, Project", s_specific },
            {
                "from a in Load0(Project) let c = a from b in Flow.Provide(S.Owned(), c) select b",
                "N0.S.Load, Project",
                s_specific
            },
            // An Ok around the value, inside a wrapper and a branch.
            {
                "Load0(Project).Then(a => Library.S.Around(Flow.Ok(a))).Then(a => S.Note(Describe.Name(a)))",
                "N0.S.Load, Project",
                s_specific
            },
            {
                "Load0(Project).Then(a => S.Keep(Number > 3 ? Flow.Ok(a) : Flow.Ok(a))).Map(a => Describe.Name(a)).Then(a => S.Note(a))",
                "N0.S.Load, Project",
                s_specific
            },
            {
                "Load0(Project).Then(a => Flow.Ok((a, 1))).Then((a, n) => S.Note(Describe.Name(a)))",
                "N0.S.Load, Project",
                s_specific
            },
            {
                "Load0(Project).Then(a => Library.S.Around(Load0(a).Map(b => (b, a)))).Then(t => S.Note(Describe.Name(t.Item2)))",
                "N0.S.Load, N0.S.Load, Project",
                s_specific
            },
            {
                "Load0(Project).Then(a => S.Keep(Load0(a).Map(b => (b, a)))).Then(t => S.Note(Describe.Name(t.Item2)))",
                "N0.S.Load, N0.S.Load, Project",
                s_specific
            },
            {
                "Library.S.Around(Load0(Project).Then(a => Number > 3 ? Flow.Ok(a) : Flow.Ok(a))).Then(t => S.Note(Describe.Name(t)))",
                "N0.S.Load, Project",
                s_specific
            },
            {
                "S.Keep(Load0(Project).Then(a => Number > 3 ? Flow.Ok(a) : Flow.Ok(a))).Then(t => S.Note(Describe.Name(t)))",
                "N0.S.Load, Project",
                s_specific
            },
            // An argument before the child of a wrapper.
            {
                "Load0(Project).Then(a => Library.S.Keyed(a, Load0(a))).Then(a => S.Note(Describe.Name(a)))",
                "N0.S.Load, N0.S.Load, Project",
                s_specific
            },
            // The chosen step is referenced, but not the one that C# binds with the wrong argument type.
            {
                "Load0(Project).Then(a => Library.S.Around(Load2(a))).Then(a => S.Note(Describe.Name(a)))",
                "N0.S.Load, N2.S.Load, String",
                s_threeNamespaces
            },
            {
                "Load0(Project).Then(a => Load2(a).Around()).Then(a => S.Note(Describe.Name(a)))",
                "N0.S.Load, N2.S.Load, String",
                s_threeNamespaces
            },
            {
                "Load0(Project).Then(a => Flow.WhenAll(Load2(a), Load0(Project))).Map((a, b) => Describe.Name(a) + Describe.Name(b)).Then(a => S.Note(a))",
                "N0.S.Load, N2.S.Load, N0.S.Load, StringSubProject",
                s_threeNamespaces
            },
            // Written types.
            {
                "Load0(Project).Map((Project a) => a).Then(a => S.Note(Describe.Name(a)))",
                "N0.S.Load, Project",
                s_specific
            },
            {
                "Load0(Project).Map<Project, Entity>(a => a).Then(a => S.Note(Describe.Name(a)))",
                "N0.S.Load, Entity",
                s_specific
            },
            {
                "Load0(Project).Then(a => a switch { SubProject s => S.Note(\"sub\"), var p => S.Note(Describe.Name(p)) })",
                "N0.S.Load, Project",
                s_specific
            },
            {
                "Load0(Project).Do(a => Load1((Entity)a)).Then(a => S.Note(Describe.Name(a)))",
                "N0.S.Load, N1.S.Load, Project",
                ["Project V -> Project", "Entity V -> Unit"]
            },
            {
                "Load0(Project).Then(a => Load1(a)).Then(a => S.Note(Describe.Name(a)))",
                "N0.S.Load, N1.S.Load, Entity",
                ["Project V -> Initiative", "Entity V -> Entity"]
            },
            {
                "from a in Load0(Project) let c = a.Next() from b in S.Note(\"\" + c) select b",
                "N0.S.Load, 11",
                ["Project V -> Project", "Entity V -> Counter"]
            },
            { "Flow.Ok(Project).Then(Load0).Then(a => S.Note(Describe.Name(a)))", "N0.S.Load, Project", s_separate }
        };

    // The namespace changes nothing about these.
    public static TheoryData<string, string, string[]> RejectedLocalCalls { get; } =
        new()
        {
            { "Load0(Project).Then(a => Number > 3 ? Flow.Ok(\"\") : Flow.Error(a))", "FOAM302 / -", s_specific },
            {
                "from a in Load0(Project) let t = new { V = a } from b in S.Note(Describe.Name(t.V)) select b",
                "FOAM222 / -",
                s_specific
            },
            {
                "Load0(Project).Then(a => S.Note(a.Next().ToString()).Then(b => S.Note(a.Next().ToString())))",
                "FOAM201 / -",
                ["Project V -> Counter", "Entity V -> Entity"]
            },
            {
                "from a in Load0(Project) let c = a.Next() from b in S.Note(\"\" + c) select b",
                "FOAM201 / -",
                ["Project V -> Counter", "Entity V -> Entity"]
            },
            {
                "Load0(Project).Then(a => Flow.ForEach(a, i => S.Note(\"\")))",
                "FOAM201 / CS0411",
                ["Project V -> int", "Entity V -> Entity[]"]
            }
        };

    [Theory]
    [InlineData("GetById(new InitiativeId(1)).Map(a => a.Id)", "Initiatives.S.GetById")]
    [InlineData("GetById(new ProjectId(1)).Map(a => a.Id)", "Projects.S.GetById")]
    [InlineData(
        "from i in GetById(new InitiativeId(1)) from p in GetById(new ProjectId(2)) select i.Id + p.Id",
        "Initiatives.S.GetById, Projects.S.GetById")]
    public async Task Link_Should_ChooseTheLocalStep_When_AReferencedStepHasTheSameName(string body, string expected)
    {
        // arrange
        var library = new CompilationTest(
            OverloadObservation.Model + GetByIdModel + DeclareGetById("Projects", "Project"),
            "Library").Run();
        library.AssertValid();
        var test = new CompilationTest(
            "#nullable enable\n" + DeclareGetById("Initiatives", "Initiative"),
            reference: library.EmitReference());
        test.Add(
            DeclareCaller(body, "int", "using static Initiatives.SExtensions;\nusing static Projects.SExtensions;"),
            "Caller.cs");

        // act
        var observation = await OverloadObservation.ReadAsync(test, entry: Entry, library: library);

        // assert
        Assert.Equal(
            new OverloadObservation(expected, expected, expected, "-", "-").ToString(),
            observation.ToString());
    }

    [Theory]
    [MemberData(nameof(LocalCalls))]
    public async Task Link_Should_EqualTheQualifiedCall_When_OneOverloadIsLocal(
        string body,
        string expected,
        string[] overloads)
    {
        // arrange
        var (test, qualified, library) = CreateLocalCall(body, overloads);

        // act, assert
        await CheckEqualsQualifiedAsync(test, qualified, library, expected);
    }

    // C# gives the value the type of the other step until the factories exist, or no type at all when the call names
    // the namespace. The linked plan has the type of the local step in both cases.
    [Theory]
    [InlineData(
        "Load0(Project).Then(a => Load0(a).Map(b => (b, a)).Around()).Then(t => S.Note(Describe.Name(t.Item2)))",
        "N0.S.Load, N0.S.Load, Project")]
    [InlineData(
        "Load0(Project).Then(a => Library.S.Around(from b in Load0(a) let c = (a, b) select c)).Then(t => S.Note(Describe.Name(t.Item1)))",
        "N0.S.Load, N0.S.Load, Project")]
    [InlineData(
        "Load0(Project).Then(a => Library.S.Around(Number > 3 ? Flow.Ok(a) : Flow.Ok(a))).Then(t => S.Note(Describe.Name(t)))",
        "N0.S.Load, Project")]
    public async Task Link_Should_UseTheTypeOfTheLocalStep_When_AReferencedWrapperContainsTheValue(
        string body,
        string expected)
    {
        foreach (var plan in new[] { "Plan", "Plan.RewriteWithoutCompiledMethods()" })
        {
            // arrange
            var (test, qualified, library) = CreateLocalCall(body, s_specific);

            // act
            var observation = await OverloadObservation.ReadAsync(test, entry: Entry, library: library, plan: plan);
            var other = await OverloadObservation.ReadAsync(qualified, entry: Entry, library: library, plan: plan);

            // assert
            Assert.Equal(
                (plan, observation.CSharp, expected, OverloadObservation.None, OverloadObservation.None),
                (plan, observation.Foam, observation.Ran, observation.FoamDiagnostics, observation.CSharpErrors));
            Assert.Equal((plan, observation), (plan, other));
        }
    }

    [Theory]
    [MemberData(nameof(RejectedLocalCalls))]
    public async Task Link_Should_RejectLikeTheQualifiedCall_When_OneOverloadIsLocal(
        string body,
        string expected,
        string[] overloads)
    {
        // arrange
        var (test, qualified, library) = CreateLocalCall(body, overloads);

        // act
        var observation = await OverloadObservation.ReadAsync(test, entry: Entry, library: library);
        var other = await OverloadObservation.ReadAsync(qualified, entry: Entry, library: library);

        // assert
        Assert.Equal((other with { CSharp = observation.CSharp }).ToString(), observation.ToString());
        Assert.Equal(expected, $"{observation.FoamDiagnostics} / {observation.CSharpErrors}");
    }

    // C# gives the value the type of the other step until the factories exist. When the call names the namespace, the
    // value has no type at all, and the referenced step takes the type of the linked plan.
    [Theory]
    [InlineData(
        "Load0(Project).Then(a => Library.S.Tagged(Load0(a), a)).Then(t => S.Note(Describe.Name(t)))",
        "N0.S.Load, N0.S.Load, Project")]
    [InlineData(
        "Load0(Project).Then(a => Load0(a).Tagged(a)).Then(t => S.Note(Describe.Name(t)))",
        "N0.S.Load, N0.S.Load, Project")]
    [InlineData("Load0(Project).Then(a => Library.S.Show(a)).Map(a => Describe.Name(a))", "N0.S.Load, Show Project")]
    // The type of the member is right, but it comes from the value of the other step.
    [InlineData(
        "Load0(Project).Then(a => Library.S.Tagged(Load0(a), a.Id)).Then(t => S.Note(Describe.Name(t)))",
        "N0.S.Load, N0.S.Load, Project")]
    public async Task Link_Should_RejectOnlyTheGuessedType_When_TheValueDecidesATypeArgumentOfAReferencedStep(
        string body,
        string expected)
    {
        // arrange
        var (test, qualified, library) = CreateLocalCall(body, s_specific);

        // act
        var observation = await OverloadObservation.ReadAsync(test, entry: Entry, library: library);
        var other = await OverloadObservation.ReadAsync(qualified, entry: Entry, library: library);

        // assert
        Assert.Equal(("FOAM206", OverloadObservation.None), (observation.FoamDiagnostics, observation.CSharpErrors));
        Assert.Equal(
            (other.CSharp, expected, OverloadObservation.None, OverloadObservation.None),
            (other.Foam, other.Ran, other.FoamDiagnostics, other.CSharpErrors));
    }

    [Theory]
    [InlineData("Library.S.Around(Load0(Project)).Map(a => \"\" + a?.Id)")]
    [InlineData("Library.S.Around(Load0(Project).Map(a => (a, 1))).Map((a, n) => \"\" + a?.Id + n)")]
    public void Link_Should_KeepTheNullabilityOfTheValue_When_AReferencedWrapperContainsTheCall(string body)
    {
        // arrange
        var (test, _, _) = CreateLocalCall(body, ["Project V -> Project? = null", "Entity V -> Entity"]);

        // act
        var run = test.Run();

        // assert
        Assert.DoesNotContain(
            run.GeneratorDiagnostics.Concat(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)),
            static issue => issue.Severity >= DiagnosticSeverity.Warning);
    }

    // The value is an Initiative. C# gives it the type Project until the factories exist.
    [Fact]
    public async Task Link_Should_SuggestNoTypeArgument_When_CSharpGuessesTheValue()
    {
        // arrange
        var (test, _, _) = CreateLocalCall(
            "Library.S.Around(Load0(Project).Then(a => Load1(a))).Map(a => \"\")",
            ["Project V -> Initiative", "<T>T V -> T"]);

        // act
        var issue = Assert.Single(await test.Run(allowAuthoredErrors: true).AnalyzeAsync());

        // assert
        Assert.Equal("FOAM206", issue.Id);
        Assert.StartsWith(
            "Foam cannot infer the type arguments for 'Load(a)' in 'App.Caller'. Specify the type arguments "
                + "explicitly: 'Load<T>(a)'. Replace the type parameter names with actual types.",
            issue.GetMessage(),
            StringComparison.Ordinal);
    }

    [Theory]
    // C# finds no better one.
    [InlineData(
        "Load(Project).Map(a => \"\")",
        "Load(Project)",
        "CS0121",
        "IReadable V -> Project",
        "IOwned V -> Entity")]
    [InlineData(
        "Flow.Ok(Project).Then(Load).Map(a => \"\")",
        "Load",
        "CS0411",
        "IReadable V -> Project",
        "IOwned V -> Entity")]
    // C# picks one, but Foam does not know the types of a generic or referenced method group.
    [InlineData("Flow.Ok(Project).Then(Load).Map(a => \"\")", "Load", "-", "<T>T V -> T", "Entity V -> Entity")]
    [InlineData(
        "Load(Project).Then(Load)",
        "Load",
        "-",
        "Project V -> SubProject",
        "Entity V -> Entity",
        "SubProject V -> string")]
    public async Task Link_Should_AskForTheNamespace_When_FoamCannotProveTheChoice(
        string body,
        string site,
        string errors,
        params string[] overloads)
    {
        // arrange
        var (test, _, library) = CreateLocalCall(body, overloads);

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var issue = Assert.Single(await run.AnalyzeAsync());
        var observation = await OverloadObservation.ReadAsync(test, entry: Entry, library: library);

        // assert
        var caller = run.Input.SyntaxTrees.Single(static tree => tree.FilePath == "Caller.cs").ToString();
        var span = issue.Location.SourceSpan;
        Assert.Equal(("FOAM202", site), (issue.Id, caller.Substring(span.Start, span.Length)));
        Assert.Equal((errors, OverloadObservation.None), (observation.CSharpErrors, observation.Ran));
    }

    // The steps differ in everything that a contract has: value, errors, conditions and scoped values.
    private const string DifferentContracts = """

        namespace NAMESPACE
        {
            using Foam;
            using Model;
            public sealed record NotFound;
            public static partial class S
            {
                [Step] public sealed partial record Load(INPUT V)
                {
                    CONDITION
                    private Result<VALUE> Execute(SCOPE)
                        => V is null ? Flow.Error(new NotFound()) : Flow.Ok(Ran.Add("NAMESPACE.S.Load", new VALUE(1)));
                }
                [Step] public sealed partial record Rename([Requires<Lease>] VALUE V)
                {
                    private Result<string> Execute() => Flow.Ok(Ran.Add("NAMESPACE.S.Rename", ""));
                }
            }
        }
        """;

    private const string LoadAndRename = "from a in Load(Project) let c = a from b in Local.S.Rename(c) select b";

    // The pattern keeps the value, so what the local step establishes holds for the variable.
    private const string LoadAndMatch = "Load(Project).Then(a => a is VALUE v ? Local.S.Rename(v) : Local.S.Rename(a))";

    [Theory]
    // Only the referenced step needs a scoped value, which nothing provides.
    [InlineData(LoadAndRename, "Project", "Entity", true, false, "-", "Local.S.Load, Local.S.Rename")]
    // Only the referenced step establishes the condition.
    [InlineData(LoadAndRename, "Project", "Entity", false, true, "FOAM403", "-")]
    // One step returns a struct and the other one a class.
    [InlineData(LoadAndMatch, "Money", "Entity", true, false, "-", "Local.S.Load, Local.S.Rename")]
    [InlineData(LoadAndMatch, "Project", "Money", true, false, "-", "Local.S.Load, Local.S.Rename")]
    public async Task Link_Should_UseTheContractOfTheLocalStep_When_TheReferencedOneDiffers(
        string body,
        string localValue,
        string referencedValue,
        bool isLocalChecked,
        bool isReferencedChecked,
        string diagnostics,
        string ran)
    {
        // arrange
        body = body.Replace("VALUE", localValue, StringComparison.Ordinal);
        var library = new CompilationTest(
            OverloadObservation.Model
                + Declare("Shared", "Entity", referencedValue, "[Scoped] Lease lease", isReferencedChecked),
            "Library").Run();
        library.AssertValid();
        var test = new CompilationTest(
            "#nullable enable\n" + Declare("Local", "Project", localValue, "", isLocalChecked),
            reference: library.EmitReference());
        const string usings = "using Local;\nusing static Local.SExtensions;\nusing static Shared.SExtensions;";
        test.Add(DeclareCaller(body, "string", usings), "Caller.cs");
        var qualified = test.Fork();
        qualified.Replace(
            "Caller.cs",
            DeclareCaller(body.Replace("Load(", "Local.S.Load(", StringComparison.Ordinal), "string", usings));

        // act
        var observation = await OverloadObservation.ReadAsync(test, entry: Entry, library: library);
        var contract = ReadCallerContract(test);

        // assert
        Assert.Equal(
            (diagnostics, OverloadObservation.None, ran),
            (observation.FoamDiagnostics, observation.CSharpErrors, observation.Ran));
        Assert.Equal(ReadCallerContract(qualified), contract);
        Assert.Contains("Local.NotFound", contract, StringComparison.Ordinal);
        Assert.DoesNotContain("Shared.NotFound", contract, StringComparison.Ordinal);
        Assert.DoesNotContain("Model.Lease", contract, StringComparison.Ordinal);

        static string Declare(string ns, string input, string value, string scope, bool isChecked)
            => DifferentContracts
                .Replace("NAMESPACE", ns, StringComparison.Ordinal)
                .Replace("INPUT", input, StringComparison.Ordinal)
                .Replace("VALUE", value, StringComparison.Ordinal)
                .Replace("CONDITION", isChecked ? "[return: Proves<Lease>]" : "", StringComparison.Ordinal)
                .Replace("SCOPE", scope, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Link_Should_EqualAFreshBuild_When_TheLocalStepIsEdited()
    {
        const string body = "from a in Load(Project) let c = a from b in S.Note(Describe.Name(c)) select b";
        var library = new CompilationTest(
            OverloadObservation.Model + Declare(["", "Entity V -> Entity"], Layout.Mixed, static i => i == 1),
            "Library").Run();
        library.AssertValid();
        var test = new CompilationTest("#nullable enable\n" + LocalHelpers, reference: library.EmitReference());
        test.Add("namespace N0 { public static partial class SExtensions; }", "Empty.cs");
        test.Add(DeclareCaller(body, "string", Import(2)), "Caller.cs");
        await CheckAsync("only the referenced step", "N1.S.Load, Entity");

        test.Add(DeclareLocal("Project V -> Project"), "Local.cs");
        await CheckAsync("add the local step", "N0.S.Load, Project");

        test.Replace("Local.cs", DeclareLocal("Initiative V -> Project"));
        await CheckAsync("change its input to one that does not fit", "N1.S.Load, Entity");

        test.Replace("Local.cs", DeclareLocal("SubProject V -> Project"));
        test.Replace(
            "Caller.cs",
            DeclareCaller(body.Replace("Load(Project)", "Load(Sub)", StringComparison.Ordinal), "string", Import(2)));
        await CheckAsync("change the argument and the input", "N0.S.Load, Project");

        test.Replace("Local.cs", DeclareLocal("SubProject V -> Initiative"));
        await CheckAsync("change its value", "N0.S.Load, Initiative");

        test.Replace("Local.cs", DeclareLocal("SubProject V -> Entity"));
        await CheckAsync("change its value to the one of the referenced step", "N0.S.Load, Entity");

        test.Remove("Local.cs");
        await CheckAsync("remove the local step", "N1.S.Load, Entity");

        async Task CheckAsync(string edit, string expected)
        {
            var fork = test.Fork();
            var edited = test.Run(allowAuthoredErrors: true);
            Assert.Equal(ReadFiles(test.RunFresh()), ReadFiles(edited));
            var observation = await OverloadObservation.ReadAsync(fork, entry: Entry, library: library);
            Assert.Equal(
                (edit, expected, observation.CSharp, OverloadObservation.None),
                (edit, observation.Ran, observation.Foam, observation.FoamDiagnostics));
        }

        static string DeclareLocal(string overload)
            => "#nullable enable\n" + DeclareGroupedOverload(0, overload, Layout.Mixed);

        static IEnumerable<(string Name, string Source)> ReadFiles(RunResult run)
            => run.Result.GeneratedSources.Select(static file => (file.HintName, file.SourceText.ToString()));
    }

    private static (CompilationTest Test, CompilationTest Qualified, RunResult Library) CreateLocalCall(
        string body,
        string[] overloads)
    {
        var library = new CompilationTest(
            OverloadObservation.Model
                + Counter
                + PatternModel
                + ReferencedWrapper
                + ReferencedHelpers
                + Declare(overloads, Layout.Mixed, static i => i > 0),
            "Library").Run();
        library.AssertValid();
        var test = new CompilationTest(
            "#nullable enable\n" + Declare(overloads, Layout.Mixed, static i => i == 0) + LocalHelpers,
            reference: library.EmitReference());
        var usings = "using Library;\n" + Import(overloads.Length);
        test.Add(DeclareCaller(IndexedCall().Replace(body, "Load"), "string", usings), "Caller.cs");
        var qualified = test.Fork();
        var qualifiedBody = IndexedCall()
            .Replace(body, "N$1.S.Load")
            .Replace("Then(N0.S.Load)", "Then(value => N0.S.Load(value))", StringComparison.Ordinal);
        qualified.Replace("Caller.cs", DeclareCaller(qualifiedBody, "string", usings));
        return (test, qualified, library);
    }

    private static async Task CheckEqualsQualifiedAsync(
        CompilationTest test,
        CompilationTest qualified,
        RunResult library,
        string expected)
    {
        foreach (var plan in new[] { "Plan", "Plan.RewriteWithoutCompiledMethods()" })
        {
            var observation = await OverloadObservation.ReadAsync(test, entry: Entry, library: library, plan: plan);
            var other = await OverloadObservation.ReadAsync(qualified, entry: Entry, library: library, plan: plan);

            // The names in the qualified call count as calls too.
            Assert.Equal((other with { CSharp = observation.CSharp }).ToString(), observation.ToString());
            Assert.Equal(
                (plan, observation.CSharp, expected, OverloadObservation.None, OverloadObservation.None),
                (plan, observation.Foam, observation.Ran, observation.FoamDiagnostics, observation.CSharpErrors));
        }
        Assert.Equal(ReadCallerContract(qualified), ReadCallerContract(test));
    }

    private static string ReadCallerContract(CompilationTest test)
        => string.Join(
            "\n",
            test.Run()
                .Output.GetTypeByMetadataName("App.Caller")!
                .GetAttributes()
                .Where(static attribute => attribute.AttributeClass!.Name == nameof(StepContractAttribute))
                .Select(static attribute => attribute.ToString()));

    [GeneratedRegex(@"Load(\d)")]
    private static partial Regex IndexedCall();

    private static string DeclareGetById(string ns, string type)
        => $$"""

            namespace {{ns}}
            {
                using Foam;
                using Model;
                public static partial class S
                {
                    [Step] public sealed partial record GetById({{type}}Id Id)
                    {
                        private Result<{{type}}> Execute()
                            => Flow.Ok(Ran.Add("{{ns}}.S.GetById", new {{type}}(Id.Value)));
                    }
                }
            }
            """;
}
