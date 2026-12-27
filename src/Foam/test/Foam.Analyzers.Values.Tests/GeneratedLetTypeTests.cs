using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Another generator can change the type of a <c>let</c> value after Foam wrote the plan, which keeps the value in the
/// type that Foam saw. The build fails at the authored value when the new type does not convert to that type.
/// </summary>
public sealed class GeneratedLetTypeTests
{
    private const string Dynamic = """
        public static partial class Late
        {
            public static dynamic Flag(this int id, int value) => id > 1;
            public static dynamic Size(this int id, int value) => id + 10;
        }
        """;

    // C# tests this type with its operator true, because it does not convert to 'bool'.
    private const string Testable = """
        public static partial class Late { public static Truth Flag(this int id, int value) => new(id > 1); }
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
        public static partial class Late { public static Setting Flag(this int id, int value) => new(id > 1); }
        public sealed record Setting(bool Value)
        {
            public static implicit operator bool(Setting value) => value.Value;
        }
        """;

    private const string Long =
        "public static partial class Late { public static long Size(this int id, int value) => id + 10L; }";

    private const string Short =
        "public static partial class Late { public static short Size(this int id, int value) => 7; }";

    private const string Text =
        "public static partial class Late { public static string Size(this int id, int value) => \"z\" + id; }";

    private const string Box = """
        public static partial class Late { public static Box Size(this int id, int value) => new(id); }
        public sealed record Box(int Value) { public static implicit operator string(Box value) => "b" + value.Value; }
        """;

    private const string RefStruct = """
        public static partial class Late { public static Part Size(this int id, int value) => new(); }
        public ref struct Part;
        """;

    [Theory]
    [InlineData("from i in Load(Id) let b = {V} from r in Num(i) select r", "i.Flag(1)")]
    [InlineData("from i in Load(Id) let b = {V} from r in b ? Num(i) : Num(0) select r", "i.Flag(1)")]
    [InlineData("from i in Load(Id) let b = {V} from r in b ? Num(i) : Num(0) select r", "i.Known(1) && i.Flag(1)")]
    [InlineData("from i in Load(Id) let b = {V} from r in i.Known(1) && b ? Num(i) : Num(0) select r", "!i.Flag(1)")]
    [InlineData(
        "from i in Load(Id) let b = {V} where b ? Ok() : Error(new Gone(i)) from r in Num(i) select r",
        "i.Flag(1)")]
    [InlineData("from i in Load(Id) let b = {V} let c = b && i.Known(1) from r in Num(i) select r + c", "i.Flag(1)")]
    [InlineData("from i in Load(Id) from r in Num(i) let b = {V} select r + b", "i.Flag(1)")]
    [InlineData("Load(Id).Then(i => from j in Load(i) let b = {V} from r in Num(j) select r)", "j.Flag(1)")]
    public Task Analyze_Should_RejectTheValue_When_ItsNewTypeIsOnlyTestable(string plan, string value)
        => AssertRejectsAsync(
            plan,
            value,
            Testable,
            "'App.Truth', not 'bool'",
            "'App.Truth' has no conversion to 'bool', so write '(x ? true : false)' for an operand 'x' of that type.");

    [Theory]
    [InlineData("i.Size(1)", Long, "long", "int")]
    [InlineData("i.Size(1) + 1", Long, "long", "int")]
    [InlineData("i > 1 ? i.Size(1) : 0", Long, "long", "int")]
    [InlineData("i switch { > 1 => i.Size(1), _ => 0 }", Long, "long", "int")]
    [InlineData("new[] { i.Size(1) }", Long, "long[]", "int[]")]
    [InlineData("(i.Size(1), 2)", Long, "(long, int)", "(int, int)")]
    [InlineData("i.Size(1)", Text, "string", "int")]
    [InlineData("i.Size(1)", Box, "App.Box", "int")]
    [InlineData("new[] { i.Size(1) }", Dynamic, "dynamic[]", "int[]")]
    public Task Analyze_Should_RejectTheValue_When_ItsNewTypeDoesNotConvert(
        string value,
        string generated,
        string type,
        string planned)
        => AssertRejectsAsync(
            "from i in Load(Id) let s = {V} from r in Num(i) select r",
            value,
            generated,
            $"'{type}', not '{planned}'",
            $"Cast the value to '{type}'. If another generator declares that type, cast to a type that Foam can see.");

    [Theory]
    [InlineData("let b = i.Flag(1) from r in b ? Num(i) : Num(0) select r", Dynamic)]
    [InlineData("let b = i.Known(1) && i.Flag(1) from r in b ? Num(i) : Num(0) select r", Dynamic)]
    [InlineData("let b = i.Flag(1) from r in Num(i) select r", Dynamic)]
    [InlineData("let s = i.Size(1) from r in Num(i) select r", Dynamic)]
    [InlineData("let b = i.Flag(1) from r in b ? Num(i) : Num(0) select r", Convertible)]
    [InlineData(
        "let b = i.Known(1) && i.Flag(1) where b ? Ok() : Error(new Gone(i)) from r in Num(i) select r",
        Convertible)]
    [InlineData("let s = i.Size(1) from r in Num(i) select r + s", Short)]
    [InlineData("let s = i.Size(1) from r in Num(i) select r + s", "")]
    // The plan has the second value as 'bool[]', because it reads the first one as a 'bool'.
    [InlineData("let b = i.Flag(1) let c = new[] { b } from r in c[0] ? Num(i) : Num(0) select r", Convertible)]
    // What the messages recommend.
    [InlineData("let b = i.Known(1) && (i.Flag(1) ? true : false) from r in b ? Num(i) : Num(0) select r", Testable)]
    [InlineData("let s = (long)i.Size(1) from r in Num(i) select r + s", Long)]
    [InlineData("let s = (long[])new[] { i.Size(1) } from r in Num(i) select r + s[0]", Long)]
    [InlineData("let s = (string)i.Size(1) from r in Num(i) select r + s", Text)]
    [InlineData("let s = (string)i.Size(1) from r in Num(i) select r + s", Box)]
    public async Task Run_Should_GiveTheValueOfCSharp_When_TheValueConverts(string rest, string generated)
    {
        // act
        var run = Run("from i in Load(Id) " + rest, generated);

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        foreach (var id in new[] { 0, 1, 5 })
        {
            await AuthoredResult.AssertSameAsync<string>(run.Output, "App.Run", id);
        }
    }

    [Fact]
    public async Task Analyze_Should_StaySilent_When_CSharpReportsAnErrorInTheValue()
    {
        // act
        var run = Run("from i in Load(Id) let s = i.Size(1) from r in Num(i) select r", RefStruct);

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Contains(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            issue => issue.Id == "CS0828" && run.Input.ContainsSyntaxTree(issue.Location.SourceTree));
    }

    private static async Task AssertRejectsAsync(
        string plan,
        string value,
        string generated,
        string types,
        string advice)
    {
        // act
        var run = Run(plan.Replace("{V}", value, StringComparison.Ordinal), generated);

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var issue = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal(("FOAM206", DiagnosticSeverity.Error), (issue.Id, issue.Severity));
        Assert.Equal(
            value,
            issue
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(issue.Location.SourceSpan));
        Assert.Equal(
            $"'{value}' in 'global::App.Run' binds to the wrong operation. The value has the type {types}. Another "
                + $"source generator changed the type of an operand. {advice} See "
                + "https://chillicream.com/docs/foam/diagnostics/foam206 or docs/diagnostics/foam206.md in the Foam "
                + "package.",
            issue.GetMessage());
    }

    private static RunResult Run(string plan, string generated)
    {
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static App.Steps;
            using static Foam.Flow;

            namespace App;

            public sealed record Gone(int Id);
            [Step] public partial record Num(int Id) { private string Execute() => "n" + Id; }
            [Step] public partial record Load(int Id) { private int Execute() => Id; }
            public static partial class Late
            {
                public static bool Known(this int id, object value) => id > 0;
                public static bool Flag(this int id, object value) => id > 1;
                public static int Size(this int id, object value) => id + 10;
            }
            [Step] public sealed partial record Run(int Id)
            {
                private IStep<string> Execute() => {{plan}};
            }
            """);
        // What C# needs for a dynamic value.
        test.AddReference(
            MetadataReference.CreateFromFile(
                typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location));
        test.AddReference(
            MetadataReference.CreateFromFile(typeof(Microsoft.CSharp.RuntimeBinder.Binder).Assembly.Location));

        var run = test.Run();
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
