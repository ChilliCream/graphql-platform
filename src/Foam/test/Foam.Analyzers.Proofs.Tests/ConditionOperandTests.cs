using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Another generator can change the type of an operand after Foam wrote the plan, which tests the condition as a
/// <c>bool</c>. The build then fails at the authored condition, or the plan gives the value of C#.
/// </summary>
public sealed class ConditionOperandTests
{
    private const string Dynamic =
        "public static partial class Flags { public static dynamic Flag(this int id, int value) => id > 1; }";

    // C# tests this type with its operator true, because it does not convert to 'bool'.
    private const string Testable = """
        public static partial class Flags { public static Truth Flag(this int id, int value) => new(id > 1); }
        public sealed record Truth(bool Value)
        {
            public static implicit operator Truth(bool value) => new(value);
            public static Truth operator &(Truth left, Truth right) => new(left.Value & right.Value);
            public static Truth operator |(Truth left, Truth right) => new(left.Value | right.Value);
            public static Truth operator !(Truth value) => new(!value.Value);
            public static bool operator true(Truth value) => value.Value;
            public static bool operator false(Truth value) => !value.Value;
        }
        """;

    private const string Convertible = """
        public static partial class Flags { public static Setting Flag(this int id, int value) => new(id > 1); }
        public sealed record Setting(bool Value)
        {
            public static implicit operator bool(Setting value) => value.Value;
        }
        """;

    private const string Cast = "Cast the operands to 'bool'.";
    private const string Test =
        "'App.Truth' has no conversion to 'bool', so write '(x ? true : false)' for an operand 'x' of that type.";

    [Theory]
    [InlineData("{C} ? Num(Id) : Num(0)", "Id.Known(1) && Id.Flag(1)")]
    [InlineData("{C} ? Num(Id) : Num(0)", "Id.Flag(1)")]
    [InlineData("{C} ? Num(0) : Num(Id)", "!Id.Flag(1) || Id.Known(1)")]
    [InlineData("Id > 9 ? Num(0) : ({C} ? Num(Id) : Num(0))", "false || Id.Flag(1)")]
    [InlineData("{C} ? Num(Id) : Num(0)", "Id.Flag(1) is var f && f")]
    [InlineData("{C} ? Text(Name) : Num(0)", "Name != null && Id.Flag(1)")]
    [InlineData("Id > 0 ? ({C} ? Num(Id) : Num(2)) : Num(Id)", "Id.Known(1) && Id.Flag(1)")]
    [InlineData("{C} ? (Id > 3 ? Num(Id) : Num(2)) : Num(0)", "Id.Known(1) && Id.Flag(1)")]
    [InlineData("{C} ? Load(Id).Map(i => \"m\" + i) : Num(0)", "Id.Known(1) && Id.Flag(1)")]
    [InlineData("Load(Id).Then(i => {C} ? Num(i) : Num(0))", "i.Known(1) && i.Flag(1)")]
    [InlineData("Load(Id).Then(i => {C} ? Num(k) : Num(i))", "i is var k && k.Flag(1)")]
    [InlineData("Lose(Id).OrElse(e => {C} ? Num(Id) : Num(0))", "Id.Known(1) && Id.Flag(1)")]
    [InlineData("from i in Load(Id) from r in {C} ? Num(i) : Num(0) select r", "i.Known(1) && i.Flag(1)")]
    [InlineData(
        "from i in Load(Id) where {C} ? Ok() : Error(new Gone(i)) from r in Num(i) select r",
        "i.Known(1) && i.Flag(1)")]
    public async Task Analyze_Should_RejectTheCondition_When_AnotherGeneratorChangesAnOperand(
        string plan,
        string condition)
    {
        await AssertRejectsAsync(plan, condition, Dynamic, "dynamic", Cast);
        await AssertRejectsAsync(plan, condition, Testable, "App.Truth", Test);
    }

    [Fact]
    public async Task Analyze_Should_RejectTheCondition_When_NoBranchReadsAName()
        // The plan cannot test the value, also without a copy of the condition in a branch.
        => await AssertRejectsAsync("{C} ? Num(1) : Num(0)", "Id.Flag(1)", Testable, "App.Truth", Test);

    [Fact]
    public async Task Analyze_Should_RejectOnlyTheChangedCondition_When_AnotherOneIsAuthoredAsDynamic()
        => await AssertRejectsAsync(
            "Get.Dynamic(Id) ? ({C} ? Num(Id) : Num(2)) : Num(Id)",
            "Id.Flag(1)",
            Dynamic,
            "dynamic",
            Cast);

    [Theory]
    [InlineData("Id.Known(1) && Id.Flag(1) ? Num(1) : Num(0)")]
    [InlineData("Id.Known(1) && (bool)Id.Flag(1) ? Num(Id) : Num(0)")]
    // C# knows that the first branch never runs.
    [InlineData("false && Id.Flag(1) ? Num(Id) : Num(0)")]
    [InlineData("from i in Load(Id) let b = i.Known(1) && (bool)i.Flag(1) from r in b ? Num(i) : Num(0) select r")]
    [InlineData("from i in Load(Id) let b = (bool)i.Flag(1) from r in i.Known(1) && b ? Num(i) : Num(0) select r")]
    [InlineData("Load(Id).Map(i => i.Known(1) && i.Flag(1) ? \"a\" + i : \"b\")")]
    [InlineData("Id switch { > 0 when Id.Known(1) && Id.Flag(1) => Num(Id), _ => Num(0) }")]
    [InlineData("Id switch { var x when x.Known(1) && x.Flag(1) => Num(x), _ => Num(Id) }")]
    [InlineData("Id.Flag(1) switch { true => Num(Id), _ => Num(0) }")]
    [InlineData("Lose(Id).OrElse(e => e switch { Gone g when g.Id.Flag(1) => Num(g.Id), _ => Num(0) })")]
    public Task Run_Should_GiveTheValueOfCSharp_When_ThePlanCanTestADynamicValue(string plan)
        => AssertSameAsync(plan, Dynamic);

    [Theory]
    [InlineData("Id.Known(1) && (Id.Flag(1) ? true : false) ? Num(Id) : Num(0)", Testable)]
    [InlineData("Load(Id).Map(i => i.Known(1) && i.Flag(1) ? \"a\" + i : \"b\")", Testable)]
    [InlineData("Id switch { > 0 when Id.Known(1) && Id.Flag(1) => Num(Id), _ => Num(0) }", Testable)]
    [InlineData("Id.Known(1) && Id.Flag(1) ? Num(Id) : Num(0)", Convertible)]
    [InlineData("Id.Known(1) && Id.Flag(1) ? Num(Id) : Num(0)", "")]
    [InlineData("Get.Dynamic(Id) ? Num(Id) : Num(0)", "")]
    public Task Run_Should_GiveTheValueOfCSharp_When_ThePlanCanTestTheOperand(string plan, string generated)
        => AssertSameAsync(plan, generated);

    [Fact]
    public async Task Analyze_Should_StaySilent_When_CSharpReportsAnErrorInTheCondition()
    {
        // act
        var run = Run("Missing && Id.Flag(1) ? Num(Id) : Num(0)", Dynamic, allowAuthoredErrors: true);

        // assert
        Assert.DoesNotContain(await run.AnalyzeAsync(), static issue => issue.Id == "FOAM206");
    }

    private static async Task AssertRejectsAsync(
        string plan,
        string condition,
        string generated,
        string type,
        string advice)
    {
        // act
        var run = Run(plan.Replace("{C}", condition, StringComparison.Ordinal), generated);

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var issue = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal(("FOAM206", DiagnosticSeverity.Error), (issue.Id, issue.Severity));
        Assert.Equal(
            condition,
            issue
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(issue.Location.SourceSpan));
        Assert.Equal(
            $"'{condition}' in 'global::App.Run' binds to the wrong operation. The condition has the type '{type}', "
                + $"but Foam read it as 'bool' before the generated code existed. {advice} See "
                + "https://chillicream.com/docs/foam/diagnostics/foam206 or docs/diagnostics/foam206.md in the Foam "
                + "package.",
            issue.GetMessage());
    }

    private static async Task AssertSameAsync(string plan, string generated)
    {
        // act
        var run = Run(plan, generated);

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        foreach (var id in new[] { 0, 1, 5 })
        {
            await AuthoredResult.AssertSameAsync<string>(run.Output, "App.Run", id);
        }
    }

    private static RunResult Run(string plan, string generated, bool allowAuthoredErrors = false)
    {
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static App.SExtensions;
            using static Foam.Flow;

            namespace App;

            public sealed record Gone(int Id);
            public static partial class S
            {
                [Step] public partial record Num(int Id) { private string Execute() => "n" + Id; }
                [Step] public partial record Text(string Value) { private string Execute() => "t" + Value; }
                [Step] public partial record Load(int Id) { private int Execute() => Id; }
                [Step] public partial record Lose(int Id) { private Result<string> Execute() => Error(new Gone(Id)); }
            }
            public static class Get { public static dynamic Dynamic(int id) => id > 0; }
            public static partial class Flags
            {
                public static bool Known(this int id, object value) => id > 0;
                public static bool Flag(this int id, object value) => id > 1;
            }
            [Step] public sealed partial record Run(int Id)
            {
                private string? Name => Id > 1 ? "ab" : null;
                private IStep<string> Execute() => {{plan}};
            }
            """);
        // What C# needs for a dynamic value.
        test.AddReference(
            MetadataReference.CreateFromFile(
                typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location));
        test.AddReference(
            MetadataReference.CreateFromFile(typeof(Microsoft.CSharp.RuntimeBinder.Binder).Assembly.Location));

        var run = test.Run(allowAuthoredErrors: allowAuthoredErrors);
        // Foam does not see what another generator adds.
        return run with
        {
            Output = run.Output.AddSyntaxTrees(
                CSharpSyntaxTree.ParseText(
                    "namespace App;\n" + generated,
                    (CSharpParseOptions)run.Output.SyntaxTrees[0].Options,
                    "Generated.cs",
                    cancellationToken: TestContext.Current.CancellationToken))
        };
    }
}
