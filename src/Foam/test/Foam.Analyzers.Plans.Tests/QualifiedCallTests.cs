using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// The same composition with its calls written in different forms. Each one runs with the leaves and the wrappers in
/// the same project and in a referenced one.
/// </summary>
public sealed partial class QualifiedCallTests
{
    private const string Leaves = """

        namespace Leaves
        {
            public static partial class S
            {
                [Foam.Step] public sealed partial record Load(Model.Project V)
                {
                    private Foam.Result<Model.Project> Execute()
                        => Foam.Flow.Ok(Model.Ran.Add("Leaves.Load", new Model.Project(V.Id + 1)));
                }
                [Foam.Step] public sealed partial record Echo<T>(T V)
                {
                    private T Execute() => Model.Ran.Add("Leaves.Echo", V);
                }
            }
        }
        """;

    private const string Wrappers = """

        namespace Wrappers
        {
            using Foam;
            public static partial class S
            {
                [Foam.Step] public sealed partial record Around<T>(Foam.IStep<T> Next)
                {
                    private Foam.IStep<T> Execute() => Next;
                }
                [Foam.Step] public sealed partial record Tagged<T, U>(Foam.IStep<T> Next, U Tag)
                {
                    private Foam.IStep<T> Execute()
                        => Foam.Flow.Ok(Model.Ran.Add("Tag " + typeof(U).Name, 0)).Then(_ => Next);
                }
                [Foam.Step] public sealed partial record Lead<T>(T Value, Foam.IStep<T> Next)
                {
                    private Foam.IStep<T> Execute() => Next;
                }
                [Foam.Step] public sealed partial record Guard<T>([Foam.Requires(nameof(T))] T Value, Foam.IStep<T> Next)
                {
                    private Foam.IStep<T> Execute() => Next;
                }
            }
        }
        """;

    // C# binds an unqualified call of a step in Leaves to these until the factories exist.
    private const string Other = """

        namespace Other
        {
            public static partial class S
            {
                [Foam.Step] public sealed partial record Load(Model.Entity V)
                {
                    private Foam.Result<Model.Entity> Execute() => Foam.Flow.Ok(Model.Ran.Add("Other.Load", V));
                }
                [Foam.Step] public sealed partial record Echo(Model.Entity V)
                {
                    private Foam.Result<Model.Entity> Execute() => Foam.Flow.Ok(Model.Ran.Add("Other.Echo", V));
                }
            }
        }
        """;

    private const string Helpers = """

        namespace App
        {
            public static class Describe
            {
                public static string It<T>(T value) => typeof(T).Name + " " + value;
            }
            public static partial class S
            {
                [Foam.Step] public sealed partial record Note(string Text)
                {
                    private Foam.Result<string> Execute() => Foam.Flow.Ok(Model.Ran.Add(Text, Text));
                }
                [Foam.Step] public sealed partial record Check([Foam.Proves<Model.Project>] Model.Project V)
                {
                    private void Execute() { }
                }
                [Foam.Step] public sealed partial record CheckEntity([Foam.Proves<Model.Entity>] Model.Entity V)
                {
                    private void Execute() { }
                }
            }
        }
        """;

    private const string StaticUsings =
        "using Leaves;\nusing Wrappers;\nusing static Leaves.SExtensions;\nusing static Wrappers.SExtensions;\n";

    private const string Entry = "new App.Caller(new Model.Project(1), 8)";

    private static readonly ConcurrentDictionary<(Setup Setup, bool Legacy), RunResult> s_libraries = new();

    [Flags]
    public enum Setup
    {
        Local = 0,
        ReferencedLeaves = 1,
        ReferencedWrappers = 2,
        Referenced = ReferencedLeaves | ReferencedWrappers,

        /// <summary>
        /// The referenced project has steps with the names of the local ones.
        /// </summary>
        SameNames = ReferencedWrappers | 4
    }

    [Theory]
    [InlineData("Load(Project).Then(a => Around(Load(a).Map(b => (b, a))))")]
    [InlineData("Load(Project).Then(a => Load(a).Map(b => (b, a)).Around())")]
    [InlineData("Load(Project).Then(a => Around(from b in Load(a) let c = (a, b) select c))")]
    [InlineData("Load(Project).Then(a => Around(Number > 3 ? Flow.Ok(a) : Flow.Ok(a)))")]
    [InlineData("Load(Project).Then(a => Around(Flow.ForEach(new[] { a }, i => Load(i))))")]
    [InlineData("Load(Project).Then(a => Around(Flow.Ok((a, 1))))")]
    [InlineData("Load(Project).Then(a => Flow.Ok((a, 1)).Around())")]
    [InlineData("Load(Project).Then(a => Around(Flow.Ok(a.Id)))")]
    [InlineData("Load(Project).Then(a => Around(Flow.Ok(new[] { a })))")]
    [InlineData("Load(Project).Then(a => Around(Number > 3 ? Flow.Ok((a, 1)) : Flow.Ok((a, 2))))")]
    // A method group of a generic step with its type argument.
    [InlineData("Flow.Ok(Project).Then(Echo<Project>)", true)]
    [InlineData("Flow.Ok(Project).Then(Echo<Project>)")]
    [InlineData("Load(Project).Then(Echo<Entity>)", true)]
    [InlineData("Load(Project).Then(Echo<Entity>)")]
    [InlineData("Load(Project).Then(a => Around(Flow.Ok(a).Then(Echo<Project>)))", true)]
    [InlineData("Load(Project).Then(a => Around(Flow.Ok(a).Then(Echo<Project>)))")]
    [InlineData("Load(Project).Then(a => Flow.Ok((a, 1))).Then(Echo<(Project, int)>)", true)]
    [InlineData("Load(Project).Then(a => Flow.Ok((a, 1))).Then(Echo<(Project, int)>)")]
    public async Task Link_Should_GiveTheSameValue_When_TheCallsNameTheNamespace(
        string body,
        bool legacyMethodGroup = false)
    {
        // arrange
        body += ".Then(v => S.Note(Describe.It(v)))";
        var qualified = Qualify(body, "Leaves.S.", "Wrappers.S.");
        var losesBinding =
            !body.Contains("Echo<", StringComparison.Ordinal)
            && !body.Contains("Around(Flow.Ok(a.Id))", StringComparison.Ordinal);
        var isTupleMethodGroup = body.Contains("Echo<(Project, int)>", StringComparison.Ordinal);
        if (!legacyMethodGroup)
        {
            qualified = QualifiedMethodGroup().Replace(qualified, "Then(value => $1(value))");
        }

        // act
        var results = new List<(string Call, OverloadObservation Result)>();
        foreach (var setup in Enum.GetValues<Setup>())
        {
            results.Add(($"{setup}, bare", await ReadAsync(setup, StaticUsings, body, legacyMethodGroup)));
            if (setup == Setup.SameNames && isTupleMethodGroup && !legacyMethodGroup)
            {
                continue;
            }

            var keepQualifiedLegacy = legacyMethodGroup || setup == Setup.SameNames && losesBinding;
            results.Add(($"{setup}, qualified", await ReadAsync(setup, StaticUsings, qualified, keepQualifiedLegacy)));
        }

        // assert
        Assert.True(
            results.All(item =>
                WithoutGroupNames(item.Result) == WithoutGroupNames(results[0].Result)
                && item.Result.Ran != OverloadObservation.None
            ),
            string.Join("\n", results));
    }

    // The value of an earlier step has no type until the plan is linked, and it decides a type argument.
    [Theory]
    [InlineData("Load(Project).Then(a => Echo(a))", true)]
    [InlineData("Load(Project).Then(a => Echo(a.Id))")]
    [InlineData("Load(Project).Then(a => Echo((a.Id, \"q\")))")]
    [InlineData("Load(Project).Then(a => Echo((a, a.Id)))", true)]
    [InlineData("Load(Project).Then(a => Around(Echo(a)))", true)]
    [InlineData("Load(Project).Then(a => Echo(a).Around())", true)]
    [InlineData("Load(Project).Then(a => Lead(a, Echo(a)))", true)]
    [InlineData("Load(Project).Then(a => Lead((a.Id, \"q\"), Load(a).Map(b => (b.Id, \"z\"))))")]
    [InlineData("Load(Project).Then(a => Tagged(Load(a), a))", true)]
    [InlineData("Load(Project).Then(a => Load(a).Tagged(a))", true)]
    [InlineData("Load(Project).Then(a => Tagged(Echo(a), (a, 1)))", true)]
    public async Task Link_Should_InferTheTypeArgument_When_AnEarlierValueDecidesIt(
        string body,
        bool keepSameNamesLegacy = false)
    {
        // arrange
        body += ".Then(v => S.Note(Describe.It(v)))";
        var qualified = Qualify(body, "Leaves.S.", "Wrappers.S.");

        // act
        var results = new List<(string Call, OverloadObservation Result)>();
        foreach (var setup in Enum.GetValues<Setup>())
        {
            results.Add(
                (
                    $"{setup}, qualified",
                    await ReadAsync(setup, StaticUsings, qualified, keepSameNamesLegacy && setup == Setup.SameNames)));
            // With another step of the same name, the bare call of Load is a guess.
            if (setup != Setup.SameNames)
            {
                results.Add(($"{setup}, bare", await ReadAsync(setup, StaticUsings, body)));
            }
        }

        // assert
        Assert.True(
            results.All(item =>
                WithoutGroupNames(item.Result) == WithoutGroupNames(results[0].Result)
                && item.Result.Ran != OverloadObservation.None
            ),
            string.Join("\n", results));
    }

    [Theory]
    // C# gives 'a' the type of the other step until the factories exist, so the bare call has a guessed type argument.
    [InlineData("Load(Project).Then(a => Tagged(Load(a), a))", Setup.SameNames, "FOAM206", "-")]
    [InlineData("Load(Project).Then(a => Lead(a, Load(a)))", Setup.SameNames, "FOAM206", "-")]
    [InlineData("Load(Project).Then(a => Tagged(Load(a), a))", Setup.ReferencedWrappers, "-", "-")]
    [InlineData("Load(Project).Then(a => Lead(a, Load(a)))", Setup.ReferencedWrappers, "-", "-")]
    public async Task Link_Should_AskForTheTypeArgument_When_ItIsNotKnownBeforeGeneration(
        string body,
        Setup setup,
        string bare,
        string qualified)
    {
        // arrange
        body += ".Then(v => S.Note(Describe.It(v)))";

        // act
        var first = await ReadAsync(setup, StaticUsings, body);
        var second = await ReadAsync(
            setup,
            StaticUsings,
            Qualify(body, "Leaves.S.", "Wrappers.S."),
            legacy: setup == Setup.SameNames);

        // assert
        Assert.Equal((bare, qualified), (first.FoamDiagnostics, second.FoamDiagnostics));
        Assert.Equal(
            (OverloadObservation.None, OverloadObservation.None),
            (first.CSharpErrors, second.CSharpErrors));
    }

    [Theory]
    [InlineData("global::Leaves.S.", "global::Wrappers.S.", "")]
    [InlineData("L.S.", "W.S.", "using L = Leaves;\nusing W = Wrappers;\n")]
    [InlineData("Remote::Leaves.S.", "Remote::Wrappers.S.", "")]
    public async Task Link_Should_GiveTheSameValue_When_AnAliasNamesTheNamespace(
        string leaves,
        string wrappers,
        string usings)
    {
        // arrange
        const string body =
            "Load(Project).Then(a => Around(Load(a).Map(b => (b, a))))"
            + ".Then((b, a) => Flow.Ok((a, b.Id)).Around().Then(t => Around(Flow.Ok((t.Item1, b)))))"
            + ".Then(v => S.Note(Describe.It(v)))";
        var isReferenced = leaves.StartsWith("Remote");
        foreach (var setup in isReferenced ? [Setup.Referenced] : Enum.GetValues<Setup>())
        {
            // act
            var legacy = setup == Setup.SameNames;
            var expected = await ReadAsync(setup, StaticUsings, body, legacy);
            var observation = await ReadAsync(setup, StaticUsings + usings, Qualify(body, leaves, wrappers), legacy);

            // assert
            Assert.Equal((setup, expected), (setup, observation));
            Assert.NotEqual(OverloadObservation.None, observation.Ran);
        }
    }

    [Fact]
    public async Task Link_Should_GiveTheSameValue_When_TheStepIsCreated()
    {
        // arrange
        const string call = "Load(Project).Then(a => Around(Flow.Ok((a, 1))))";
        const string creation =
            "new Leaves.S.Load(Project).Then(a => new Wrappers.S.Around<(Project, int)>(Flow.Ok((a, 1))))";
        const string note = ".Then(v => S.Note(Describe.It(v)))";
        foreach (var setup in Enum.GetValues<Setup>())
        {
            // act
            var expected = await ReadAsync(setup, StaticUsings, call + note);
            var observation = await ReadAsync(setup, StaticUsings, creation + note);

            // assert
            Assert.Equal(
                (setup, expected.Ran, OverloadObservation.None, OverloadObservation.None),
                (setup, observation.Ran, observation.FoamDiagnostics, observation.CSharpErrors));
            Assert.NotEqual(OverloadObservation.None, observation.Ran);
        }
    }

    // Foam does not read an alias of the factory class. The author calls the factory through its namespace.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_RejectTheCall_When_AnAliasNamesTheFactoryClass(bool legacy)
    {
        foreach (var setup in Enum.GetValues<Setup>())
        {
            // act
            var observation = await ReadAsync(
                setup,
                legacy ? StaticUsings + "using L = Leaves.Steps;\n" : StaticUsings + "using L = Leaves.SExtensions;\n",
                "Load(Project).Then(a => Around(L.Load(a))).Then(v => S.Note(Describe.It(v)))",
                legacy);

            // assert
            Assert.Equal((setup, "FOAM210"), (setup, observation.FoamDiagnostics));
        }
    }

    // An inferred type must not prove more than the type argument that the author writes. The type of 'a' is certain,
    // so the check counts wherever the steps are.
    [Theory]
    [InlineData("Check", "a", "-")]
    [InlineData("Check", "Number > 3 ? a : a", "-")]
    [InlineData("Check", "a with { Id = 2 }", "-")]
    [InlineData("Check", "(Project)a", "-")]
    [InlineData("Check", "new Project(a.Id)", "-")]
    [InlineData("Check", "(a, 1).Item1", "-")]
    [InlineData("Check", "new[] { a }[0]", "-")]
    // 'a' is a Project. With another step of the same name, C# gives it the type Entity until the factories exist.
    [InlineData("CheckEntity", "Number > 3 ? a : a", "FOAM401")]
    [InlineData("CheckEntity", "a with { Id = 2 }", "FOAM401")]
    public async Task Link_Should_ProveNothingMore_When_TheValueOfOkIsInferredInAWrapper(
        string check,
        string value,
        string expected)
    {
        // arrange
        var bare =
            $"Load(Project).Then(a => S.{check}(a).Then(Guard(a, Flow.Ok({value}))))"
            + ".Then(v => S.Note(Describe.It(v)))";
        foreach (var setup in Enum.GetValues<Setup>())
        {
            foreach (var call in new[] { bare, Qualify(bare, "Leaves.S.", "Wrappers.S.") })
            {
                // act
                var legacy = setup == Setup.SameNames && call != bare;
                var written = await ReadAsync(
                    setup,
                    StaticUsings,
                    call.Replace("Flow.Ok(", "Flow.Ok<Project>("),
                    legacy);
                var inferred = await ReadAsync(setup, StaticUsings, call, legacy);

                // assert
                Assert.Equal((setup, call, written), (setup, call, inferred));
                // The bare call of Load is a guess here, and Foam asks for the type argument of the wrapper.
                var isGuess = setup == Setup.SameNames && call == bare;
                var issues =
                    !isGuess ? expected
                    : expected == OverloadObservation.None ? "FOAM206"
                    : "FOAM206, " + expected;
                Assert.Equal(
                    (setup, call, issues, OverloadObservation.None),
                    (setup, call, inferred.FoamDiagnostics, inferred.CSharpErrors));
            }
        }
    }

    [Theory]
    [InlineData("Number > 3 ? a : a")]
    [InlineData("a with { Id = 2 }")]
    public async Task Link_Should_ReportTheBindingError_When_TheQualifiedWrapperUsesAnInferredType(string value)
    {
        // arrange
        var call = Qualify(
            $"Load(Project).Then(a => S.CheckEntity(a).Then(Guard(a, Flow.Ok({value}))))"
                + ".Then(v => S.Note(Describe.It(v)))",
            "Leaves.S.",
            "Wrappers.S.");

        // act
        var written = await ReadAsync(Setup.SameNames, StaticUsings, call.Replace("Flow.Ok(", "Flow.Ok<Project>("));
        var inferred = await ReadAsync(Setup.SameNames, StaticUsings, call);

        // assert
        Assert.Equal(
            ("FOAM206, FOAM401", OverloadObservation.None, OverloadObservation.None),
            (written.FoamDiagnostics, written.CSharpErrors, written.Ran));
        Assert.Equal(
            ("FOAM206, FOAM206", OverloadObservation.None, OverloadObservation.None),
            (inferred.FoamDiagnostics, inferred.CSharpErrors, inferred.Ran));
    }

    [Fact]
    public void Link_Should_LeaveTheConditionOpen_When_TheChildHasATypeThatGeneratedCodeCannotName()
    {
        // arrange
        var test = new CompilationTest(OverloadObservation.Model + Leaves + Wrappers + Helpers);
        test.Add(
            """
            #nullable enable
            using Foam;
            using static Wrappers.SExtensions;
            namespace App;
            [Step] public sealed partial record Caller(int Id)
            {
                private IStep<int> Execute()
                    => Flow.Ok(new Hidden(Id)).Then(h => Guard(h, Flow.Ok(h))).Map(h => h.Id);
                private sealed record Hidden(int Id);
            }
            """,
            "Caller.cs");

        // act
        var issue = Assert.Single(test.Run(allowAuthoredErrors: true).GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM407", issue.Id);
    }

    [Fact]
    public void Link_Should_AskForTheTypeArgumentOfOk_When_CSharpCannotInferIt()
    {
        // arrange
        var (test, _) = Create(Setup.Local, StaticUsings, "Load(Project).Then(y => Around(Flow.Ok([y.Id, 1])))");

        // act
        var issue = Assert.Single(test.Run(allowAuthoredErrors: true).GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM201", issue.Id);
        Assert.StartsWith(
            "'App.Caller' cannot compose 'Around(Flow.Ok([y.Id, 1]))'. The generator cannot infer the value type of "
                + "'Flow.Ok'. Specify the type argument on 'Flow.Ok', for example 'Flow.Ok<int>(y + 1)'. For this "
                + "call, replace 'T' in 'Flow.Ok<T>([y.Id, 1])' with the value type.",
            issue.GetMessage());
    }

    private static Task<OverloadObservation> ReadAsync(Setup setup, string usings, string body, bool legacy = false)
    {
        var (test, library) = Create(setup, usings, body, legacy);
        return OverloadObservation.ReadAsync(test, entry: Entry, library: library);
    }

    private static (CompilationTest Test, RunResult? Library) Create(
        Setup setup,
        string usings,
        string body,
        bool legacy = false)
    {
        var local =
            (setup.HasFlag(Setup.ReferencedLeaves) ? "" : Leaves)
            + (setup.HasFlag(Setup.ReferencedWrappers) ? "" : Wrappers)
            + Helpers;
        if (setup == Setup.SameNames)
        {
            usings += "using static Other.SExtensions;\n";
        }
        if (legacy)
        {
            local = LegacyFactoryFixture.Ungroup(local);
            usings = usings.Replace(".SExtensions;", ".Steps;", StringComparison.Ordinal);
            body = body.Replace(".S.", ".Steps.", StringComparison.Ordinal)
                .Replace("=> S.", "=> Steps.", StringComparison.Ordinal);
        }
        var library =
            setup == Setup.Local
                ? null
                : s_libraries.GetOrAdd((setup, legacy), static key => CreateLibrary(key.Setup, key.Legacy));
        var test = library is null
            ? new CompilationTest(OverloadObservation.Model + local)
            : new CompilationTest(
                "#nullable enable\n" + local,
                reference: library.EmitReference().WithAliases(["global", "Remote"]));
        test.Add(
            $$"""
            {{(library is null ? "" : "extern alias Remote;")}}
            #nullable enable
            using Foam;
            using Model;
            {{usings}}
            namespace App;
            [Step] public sealed partial record Caller(Project Project, int Number)
            {
                private IStep<string> Execute() => {{body}};
            }
            """,
            "Caller.cs");
        return (test, library);
    }

    private static RunResult CreateLibrary(Setup setup, bool legacy)
    {
        var source =
            (setup.HasFlag(Setup.ReferencedLeaves) ? Leaves : "")
            + (setup.HasFlag(Setup.ReferencedWrappers) ? Wrappers : "")
            + (setup == Setup.SameNames ? Other : "");
        var library = new CompilationTest(
            OverloadObservation.Model + (legacy ? LegacyFactoryFixture.Ungroup(source) : source),
            "Library").Run();
        library.AssertValid();
        return library;
    }

    private static OverloadObservation WithoutGroupNames(OverloadObservation observation)
        => observation with
        {
            CSharp = observation.CSharp.Replace(".S.", ".", StringComparison.Ordinal),
            Foam = observation.Foam.Replace(".S.", ".", StringComparison.Ordinal)
        };

    [GeneratedRegex(@"Then\((Leaves\.S\.Echo<[^>]+>)\)")]
    private static partial Regex QualifiedMethodGroup();

    private static string Qualify(string body, string leaves, string wrappers)
        => FactoryName().Replace(body, name => (name.ValueSpan is "Load" or "Echo" ? leaves : wrappers) + name.Value);

    [GeneratedRegex(@"(?<!\.)\b(Load|Echo|Around|Tagged|Lead|Guard)\b")]
    private static partial Regex FactoryName();
}
