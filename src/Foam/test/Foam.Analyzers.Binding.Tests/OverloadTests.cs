using System.Text;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Compares the step that Foam puts into a plan with the factory that C# binds after generation and the step that runs.
/// </summary>
public sealed partial class OverloadTests
{
    public enum Layout
    {
        /// <summary>
        /// All overloads are record classes of the project.
        /// </summary>
        Classes,

        /// <summary>
        /// All overloads are record structs of the project.
        /// </summary>
        Structs,

        /// <summary>
        /// All overloads are in a referenced project.
        /// </summary>
        Referenced,

        /// <summary>
        /// Even overloads are in the project, odd ones in a referenced project.
        /// </summary>
        Mixed
    }

    private const string Inputs =
        "Project Project, SubProject Sub, Initiative Initiative, Entity Entity, IReadable Readable, Money Money, "
        + "Money? Maybe, Kind Kind, int Number, string Text, object Any";

    private const string Entry =
        "new App.Caller(new(1), new(2), new(3), new(4), new Model.Project(5), new(6), new Model.Money(7), "
        + "Model.Kind.Second, 8, \"9\", new object())";

    private static readonly string[] s_two = ["Project V", "Initiative V"];
    private static readonly string[] s_checks = ["Project V -> Unit", "Initiative V -> Unit"];
    private static readonly string[] s_chain =
    [
        "int V -> Project",
        "Project V",
        "string V -> Initiative",
        "Initiative V"
    ];

    // The nearest overload returns a value of a type that no other overload returns.
    private static readonly string[] s_values =
    [
        "Project V -> Initiative",
        "Entity V -> int",
        "Initiative V -> string"
    ];

    // The outcome is the chosen overloads, or the diagnostics of Foam and of the compiler.
    public static TheoryData<string, string, string, string[]> Calls { get; } =
        new()
        {
            // Positions of the call.
            { "from a in Load(Project) select a", "string", "#0", s_two },
            { "from a in Load(Initiative) from b in Load(Project) select a + b", "string", "#1, #0", s_two },
            { "Load(Initiative)", "string", "#1", s_two },
            { "from a in Flow.Ok(Project) where Load(a) select a.Id", "int", "#0", s_checks },
            { "from a in Flow.Ok(Project) let b = a where Load(b) select b.Id", "int", "#0", s_checks },
            { "Flow.Ok(Project).Then(p => Load(p))", "string", "#0", s_two },
            { "Flow.Ok(Project).Then((p) => (Load((p))))", "string", "#0", s_two },
            { "Flow.Ok(Initiative).Do(p => Load(p)).Map(p => p.Id)", "int", "#1", s_checks },
            { "Flow.Ok(1).Then(Load(Initiative))", "string", "#1", s_two },
            { "Number > 3 ? Load(Project) : Load(Initiative)", "string", "#0, #1", s_two },
            { "Kind switch { Kind.First => Load(Project), _ => Load(Initiative) }", "string", "#0, #1", s_two },
            {
                "S.Deny().Then(a => Load(Project))"
                    + ".OrElse(error => error switch { Missing => Load(Initiative), _ => error })",
                "string",
                "App.S.Deny, #0, #1",
                s_two
            },
            { "Flow.WhenAll(Load(Project), Load(Initiative)).Map((a, b) => a + b)", "string", "#0, #1", s_two },
            { "Flow.ForEach(new[] { Project }, p => Load(p)).Map(x => 1)", "int", "#0", s_two },
            { "Flow.Using(Flow.Ok(new Lease()), p => Load(Project))", "string", "#0", s_two },
            // Argument types that come from earlier steps.
            { "from a in Load(1) from b in Load(a) select b", "string", "#0, #1", s_chain },
            { "from a in Load(1) let c = a from b in Load(c) select b", "string", "#0, #1", s_chain },
            { "Load(1).Map(a => a).Then(a => Load(a))", "string", "#0, #1", s_chain },
            { "from a in Load(1) let t = (a, 5) from b in Load(t.a) select b", "string", "#0, #1", s_chain },
            { "Load(1).Map(a => (a, 5)).Then((a, n) => Load(a))", "string", "#0, #1", s_chain },
            {
                "from a in Load(1) let t = new { Value = a } from b in Load(t.Value) select b",
                "string",
                "FOAM222 / -",
                s_chain
            },
            { "S.Keep(Load(Project))", "string", "App.S.Keep`1, #0", s_two },
            { "from a in S.Keep(Load(1)) from b in Load(a) select b", "string", "App.S.Keep`1, #0, #1", s_chain },
            { "Load(1).Keep().Then(a => Load(a))", "string", "App.S.Keep`1, #0, #1", s_chain },
            { "from a in Load(1) from b in Load(a.Id) select b.Id", "int", "#0, #0", s_chain },
            { "from a in Load(1) from b in Load(\"x\") from c in Load(b) select c", "string", "#0, #2, #3", s_chain },
            { "from a in Load(1) from b in (from c in Load(a) select c) select b", "string", "#0, #1", s_chain },
            { "Load(1).Then(a => a is SubProject s ? Load(s) : Load(a))", "string", "#0, #1, #1", s_chain },
            // The type of the value belongs to the chosen overload alone.
            { "from a in Load(Project) from b in Load(a) select b", "string", "#0, #2", s_values },
            { "from a in Load(Project) let c = a.Id select c", "int", "#0", s_values },
            { "Load(Project).Then(a => Load(a))", "string", "#0, #2", s_values },
            { "Load(Project).Then(Load)", "string", "#0, #2", s_values },
            { "S.Keep(Load(Project)).Then(a => Load(a))", "string", "App.S.Keep`1, #0, #2", s_values },
            { "Load(Project).Keep().Then(a => Load(a))", "string", "App.S.Keep`1, #0, #2", s_values },
            {
                "from a in S.Keep(Load(Project)) let c = a from b in Load(c) select b",
                "string",
                "App.S.Keep`1, #0, #2",
                s_values
            },
            { "Flow.WhenAll(Load(Project), Load(Entity)).Map((a, b) => a.Id + b)", "int", "#0, #1", s_values },
            { "Load(Project).Map(a => a.Id)", "int", "#0", s_values },
            { "Load(Project).Map(a => (a.Id, a)).Then((n, a) => Load(a))", "string", "#0, #2", s_values },
            {
                "from a in Load(Project) let t = (a, a.Id) from b in Load(t.a) select b + t.Item2",
                "string",
                "#0, #2",
                s_values
            },
            {
                "from t in Flow.WhenAll(Load(Project), Load(Entity)) from b in Load(t.Item1) select b",
                "string",
                "#0, #1, #2",
                s_values
            },
            { "Flow.WhenAll(Load(Project), Load(Entity)).Then((a, n) => Load(a))", "string", "#0, #1, #2", s_values },
            { "Load(Project).Then(a => a is { Id: var n } ? Flow.Ok(n) : Flow.Ok(0))", "int", "#0", s_values },
            {
                "Load(Project).Then(a => a.Id switch { 1 => Load(a), var n => Load(new Initiative(n)) })",
                "string",
                "#0, #2, #2",
                s_values
            },
            { "Flow.ForEach(new[] { Project }, p => Load(p)).Map(all => all[0].Id)", "int", "#0", s_values },
            {
                "Load(Project).Then(a => Flow.ForEach(new[] { a }, i => Load(i))).Map(all => all[0].Length)",
                "int",
                "#0, #2",
                s_values
            },
            { "(Number > 3 ? Load(Project) : Load(Project)).Map(a => a.Id)", "int", "#0, #0", s_values },
            { "Load(Project).Do(a => Load(a).Map(x => default(Unit))).Map(a => a.Id)", "int", "#0, #2", s_values },
            {
                "from a in Load(Project) let c = Math.Max(a.Id, 1) let d = a from b in Load(d) select b + c",
                "string",
                "#0, #2",
                s_values
            },
            { "Flow.Ok(Project).Then(Load).Map(a => a.Id)", "int", "#0", s_values },
            // Method groups.
            { "Flow.Ok(Project).Then(Load)", "string", "#0", s_two },
            { "Flow.Ok(Initiative).Then(Load)", "string", "#1", s_two },
            { "Flow.Ok(Project).Do(Load).Map(p => p.Id)", "int", "#0", s_checks },
            { "Flow.Ok(Initiative).Do(Load).Map(p => p.Id)", "int", "#1", s_checks },
            { "Load(1).Then(Load)", "string", "#0, #1", s_chain },
            { "Flow.Ok(Sub).Then(Load)", "string", "#0", s_two },
            { "Flow.Ok(Project).Then(Load)", "string", "FOAM202 / CS0411", ["IReadable V", "IOwned V"] },
            {
                "Flow.Ok(Project).Do(Load).Map(p => p.Id)",
                "int",
                "FOAM202 / CS0411",
                ["IReadable V -> Unit", "IOwned V -> Unit"]
            },
            { "Load(1).Then(a => Load(a)).Then(Load)", "Initiative", "#0, #1, #2", s_chain },
            // Argument conversions.
            { "Load(Entity)", "string", "#0", ["Entity V", "Project V"] },
            { "Load(Sub)", "string", "#1", ["Entity V", "Project V"] },
            { "Load(Readable)", "string", "#0", ["IReadable V", "Project V"] },
            { "Load(Project)", "string", "#1", ["IReadable V", "Project V"] },
            { "Load(Project)", "string", "FOAM202 / CS0121", ["IReadable V", "IOwned V"] },
            { "Load(Initiative)", "string", "#0", ["IReadable V", "IOwned V"] },
            { "Load(Kind)", "string", "#0", ["object V", "Project V"] },
            { "Load(null)", "string", "#1", ["Entity? V", "Project? V"] },
            { "Load(null)", "string", "FOAM202 / CS0121", ["Initiative? V", "Project? V"] },
            { "Load(null)", "string", "#1", ["int V", "Project? V"] },
            { "Load(default)", "string", "FOAM202 / CS0121", ["int V", "Project? V"] },
            { "Load(default(Money))", "string", "#0", ["Money V", "Project V"] },
            { "Load(Maybe)", "string", "#1", ["Money V", "Money? V"] },
            { "Load(Money)", "string", "#0", ["Money V", "Money? V"] },
            { "Load(1)", "string", "#1", ["long V", "int V"] },
            { "Load(1)", "string", "#0", ["long V", "double V"] },
            { "Load(1)", "string", "#0", ["byte V", "string V"] },
            { "Load(1)", "string", "#0", ["byte V", "short V"] },
            { "Load(0)", "string", "#0", ["Kind V", "string V"] },
            { "Load(0)", "string", "FOAM202 / CS0121", ["Kind V", "long V"] },
            { "Load(Kind.First)", "string", "#0", ["Kind V", "int V"] },
            { "Load(Kind)", "string", "#1", ["int V", "object V"] },
            { "Load(new(1))", "string", "FOAM202 / CS0121", ["Initiative V", "Project V"] },
            { "Load(new(1))", "string", "FOAM202 / CS0121", ["string V", "Project V"] },
            { "Load((a, b) => a + b)", "string", "#1", ["Func<int, int> V", "Func<int, int, int> V"] },
            { "Load(() => \"a\")", "string", "#1", ["Func<int> V", "Func<string> V"] },
            { "Load(int.Parse)", "string", "#0", ["Func<string, int> V", "Func<int, int> V"] },
            {
                "Load(second: 1, first: Project)",
                "string",
                "#0",
                ["Project First, int Second", "Project First, int Third"]
            },
            {
                "Load(third: 1, first: Project)",
                "string",
                "#1",
                ["Project First, int Second", "Project First, int Third"]
            },
            { "Load(Project)", "string", "#1", ["Project V, int Count = 3", "Project V"] },
            { "Load(Initiative)", "string", "#1", ["Project V", "Initiative V, int Count = 3"] },
            { "Load(Project, 1)", "string", "#1", ["Project V", "Project V, int Count"] },
            { "Load((Entity)Project)", "string", "#0", ["Entity V", "Project V"] },
            { "Load(Number > 1 ? Project : Sub)", "string", "#1", ["Entity V", "Project V"] },
            { "Load([1, 2])", "string", "#0", ["int[] V", "string V"] },
            { "Load([1, 2])", "string", "#0", ["int[] V", "IEnumerable<int> V"] },
            { "Load($\"a{Number}\")", "string", "#0", ["string V", "IFormattable V"] },
            { "Load(Text)", "string", "#0", ["string V", "object V"] },
            { "Load((1, 2))", "string", "#1", ["(string, int) V", "(int, int) V"] },
            { "Load(Project, Initiative)", "string", "#1", ["Entity A, Entity B", "Project A, Entity B"] },
            { "Load(Project, Project)", "string", "FOAM202 / CS0121", ["Entity A, Project B", "Project A, Entity B"] },
            { "Load((dynamic)Project)", "string", "FOAM202 / -", s_two },
            { "Load(Money)", "string", "- / CS1503, CS1503 (generated)", s_two },
            { "Load(Project, 1, 2)", "string", "FOAM204 / CS1501, CS1501 (generated)", s_two },
            { "Load(Unknown)", "string", "- / CS0103, CS0103 (generated)", s_two },
            // Generic arity.
            { "Load(Project)", "string", "#0", ["Project V", "<T>T V"] },
            { "Load(Text)", "string", "#1`1", ["Project V", "<T>T V"] },
            { "Load(Sub)", "string", "#1`1", ["Project V", "<T>T V"] },
            { "Load<Project>(Sub)", "string", "#1`1", ["Project V", "<T>T V"] },
            { "Load(1, \"a\")", "string", "#1`2", ["<T>T V", "<T, U>T V, U W"] },
            {
                "Load(new List<int>())",
                "string",
                "#2",
                ["<T>T V", "<T, U>List<int> V, T? W = default, U? X = default", "List<int> V"]
            }
        };

    [Theory]
    [MemberData(nameof(Calls))]
    public Task Link_Should_ChooseAsCSharp_When_TheOverloadsAreClasses(
        string body,
        string result,
        string expected,
        string[] overloads)
        => CheckAsync(Layout.Classes, body, result, expected, overloads);

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task Link_Should_ChooseAsCSharp_When_TheOverloadsAreStructs(
        string body,
        string result,
        string expected,
        string[] overloads)
    {
        var observation = await ObserveAsync(Layout.Structs, body, result, overloads);
        if (expected.Contains('#') && body.Contains("Then(Load)", StringComparison.Ordinal))
        {
            // C# rejects a struct step that returns a value as a method group in Then, also without a second overload.
            Assert.Contains("CS0315", observation.CSharpErrors.Split(", "));
            return;
        }

        AssertOutcome(expected, observation);
    }

    [Theory]
    [MemberData(nameof(Calls))]
    public Task Link_Should_ChooseAsCSharp_When_TheOverloadsAreReferenced(
        string body,
        string result,
        string expected,
        string[] overloads)
        => CheckAsync(Layout.Referenced, body, result, expected, overloads);

    [Theory]
    [MemberData(nameof(Calls))]
    public Task Link_Should_ChooseAsCSharp_When_SomeOverloadsAreReferenced(
        string body,
        string result,
        string expected,
        string[] overloads)
        => CheckAsync(Layout.Mixed, body, result, expected, overloads);

    private static async Task CheckAsync(Layout layout, string body, string result, string expected, string[] overloads)
        => AssertOutcome(expected, await ObserveAsync(layout, body, result, overloads));

    private static async Task<OverloadObservation> ObserveAsync(
        Layout layout,
        string body,
        string result,
        string[] overloads,
        string other = "")
    {
        var (test, library) = Create(layout, body, result, overloads, other);
        if (body.Contains("dynamic", StringComparison.Ordinal))
        {
            AddReference(test, typeof(System.Linq.Expressions.Expression));
            AddReference(test, typeof(Microsoft.CSharp.RuntimeBinder.Binder));
        }
        return (await OverloadObservation.ReadAsync(test, entry: Entry, library: library)).WithIndexes();
    }

    private static void AddReference(CompilationTest test, Type type)
        => test.AddReference(MetadataReference.CreateFromFile(type.Assembly.Location));

    private static void AssertOutcome(string expected, OverloadObservation observation)
    {
        Assert.False(observation.HasSilentDifference, observation.ToString());
        if (expected.Contains('#'))
        {
            Assert.Equal(
                $"plan: {expected} | C#: {expected} | Foam: - | compiler: -",
                $"plan: {observation.Foam} | C#: {observation.CSharp} | "
                    + $"Foam: {observation.FoamDiagnostics} | compiler: {observation.CSharpErrors}");
            Assert.NotEqual(OverloadObservation.None, observation.Ran);
            return;
        }
        // With a dynamic argument, a referenced candidate gives FOAM213 instead.
        // Each call of a body can have its own diagnostic.
        var diagnostics = observation.FoamDiagnostics.Replace("FOAM213", "FOAM202", StringComparison.Ordinal);
        Assert.Equal(expected, $"{string.Join(", ", diagnostics.Split(", ").Distinct())} / {observation.CSharpErrors}");
    }

    private static (CompilationTest Test, RunResult? Library) Create(
        Layout layout,
        string body,
        string result,
        string[] overloads,
        string other = "")
    {
        var grouped = overloads.Length == 1;
        var caller = DeclareCaller(body, result, grouped ? "using static N0.SExtensions;" : Import(overloads.Length));
        string Declarations(Func<int, bool> isIncluded)
            => grouped && isIncluded(0)
                ? DeclareGroupedOverload(0, overloads[0], layout)
                : Declare(overloads, layout, isIncluded);
        if (layout is Layout.Classes or Layout.Structs)
        {
            var test = new CompilationTest(OverloadObservation.Model + Declarations(static _ => true) + other);
            test.Add(caller, "Caller.cs");
            return (test, null);
        }

        var library = new CompilationTest(
            OverloadObservation.Model + Declarations(i => layout == Layout.Referenced || i % 2 == 1),
            "Library").Run();
        library.AssertValid();
        var consumer = new CompilationTest(
            "#nullable enable\n" + Declarations(i => layout == Layout.Mixed && i % 2 == 0) + other,
            reference: library.EmitReference());
        consumer.Add(caller, "Caller.cs");
        return (consumer, library);
    }

    // Overload i is the step N{i}.Load.
    private static string Declare(string[] overloads, Layout layout, Func<int, bool> isIncluded)
    {
        var text = new StringBuilder();
        for (var i = 0; i < overloads.Length; i++)
        {
            if (isIncluded(i))
            {
                text.Append(DeclareOverload(i, overloads[i], layout));
            }
        }
        return text.ToString();
    }

    // An overload is written as its positional inputs, with an optional result type after an arrow and its value after
    // an equals sign.
    private static string DeclareOverload(int index, string overload, Layout layout)
    {
        var parts = overload.Split(" -> ");
        var generic = parts[0].StartsWith('<') ? parts[0][..(parts[0].IndexOf('>') + 1)] : "";
        var inputs = parts[0][generic.Length..];
        var output = parts.Length == 1 ? ["string"] : parts[1].Split(" = ");
        var result = output[0];
        var value = output.Length == 1 ? Value(result) : output[1];
        var arity = generic.Length == 0 ? "" : "`" + generic.Split(',').Length;
        var returned = generic.Length == 0 ? $"Result<{result}>" : result;
        var ok = generic.Length == 0 ? "Flow.Ok" : "";
        var record = layout == Layout.Structs ? "readonly partial record struct" : "sealed partial record";
        return $$"""

            namespace N{{index}}
            {
                using System;
                using System.Collections.Generic;
                using Foam;
                using Model;
                [Step] public {{record}} Load{{generic}}({{inputs}})
                {
                    private {{returned}} Execute()
                        => {{ok}}(Ran.Add<{{result}}>("N{{index}}.Load{{arity}}", {{value}}));
                }
            }
            """;
    }

    private static string DeclareGroupedOverload(int index, string overload, Layout layout)
    {
        return WithGroup(DeclareOverload(index, overload, layout));
    }

    private static string WithGroup(string source)
    {
        var start = source.IndexOf("\n    [Step]", StringComparison.Ordinal) + 1;
        var end = source.LastIndexOf('}');
        var step = source[start..end].TrimEnd();
        return source[..start]
            + "    public static partial class S\n    {\n"
            + string.Join('\n', step.Split('\n').Select(static line => "    " + line))
            + "\n    }\n"
            + source[end..];
    }

    private static string Value(string type)
        => type switch
        {
            "string" => "\"\"",
            "Project" => "new Project(11)",
            "Initiative" => "new Initiative(12)",
            "SubProject" => "new SubProject(13)",
            "Project[]" => "[new Project(14)]",
            "Lease" => "new Lease()",
            _ => "default!"
        };

    private static string DeclareCaller(string body, string result, string usings, string innerUsings = "")
        => $$"""
            #nullable enable
            using System;
            using System.Collections.Generic;
            using Foam;
            using Model;
            {{usings}}
            namespace App;
            {{innerUsings}}
            [Step] public sealed partial record Caller({{Inputs}})
            {
                private IStep<{{result}}> Execute() => {{body}};
            }
            public static partial class S
            {
                [Step] public sealed partial record Keep<T>(IStep<T> Next)
                {
                    private IStep<T> Execute() => Next;
                }
                [Step] public sealed partial record Deny
                {
                    private Result<string> Execute() => Flow.Error(new Missing());
                }
            }
            """;

    private static string Import(int count)
        => string.Concat(Enumerable.Range(0, count).Select(static i => $"using static N{i}.Steps;\n"));
}
