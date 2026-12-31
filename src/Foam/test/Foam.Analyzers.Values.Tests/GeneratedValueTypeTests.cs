using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.Analyzers.Tests;

/// <summary>
/// The plan writes the type of each value that a composition computes. Another generator can change that type later.
/// The build then fails once, at the value whose type changed.
/// </summary>
public sealed class GeneratedValueTypeTests
{
    private const string Long = """
        public static partial class Late
        {
            public static long Size(this int id, int value) => id + 10L;
            public static long[] Many(this int id, int value) => [id, 2];
            public static bool Out(this int id, int value, out long size) { size = 5; return true; }
        }
        """;

    private const string Short = """
        public static partial class Late
        {
            public static short Size(this int id, int value) => 7;
            public static short[] Many(this int id, int value) => [1, 2];
        }
        """;

    // C# selects another overload for this type.
    private const string Cents =
        "public static partial class Late { public static Cents Price(this int id, int value) => new(id); }";

    private const string Dynamic =
        "public static partial class Late { public static dynamic Size(this int id, int value) => id; }";

    [Theory]
    // Map and Then
    [InlineData("Load(Id).Map(i => {V}).Map(s => \"m\" + s)", "i.Size(1)")]
    [InlineData("Load(Id).Map(i => {V}).Map(s => s + 1).Map(s => { return s + 1; }).Map(s => \"m\" + s)", "i.Size(1)")]
    [InlineData("Load(Id).Map(i => { return {V}; }).Map(s => \"m\" + s)", "i.Size(1)")]
    [InlineData("Load(Id).Map(i => {V}).Then(Num(1))", "i.Size(1)")]
    // Ok
    [InlineData("Ok({V}).Map(s => \"m\" + s)", "Id.Size(1)")]
    [InlineData("Load(Id).Then(i => Ok({V})).Map(s => \"m\" + s)", "i.Size(1)")]
    [InlineData("WhenAll(Ok({V}), Load(Id)).Map((a, b) => \"m\" + a + b)", "Id.Size(1)")]
    [InlineData("LoseOne(Id).OrElse(e => Ok({V})).Map(s => \"m\" + s)", "Id.Size(1)")]
    [InlineData("Validate(Ok({V}), LoseOne(Id)).Map((a, b) => \"m\" + a + b)", "Id.Size(1)")]
    // The type of the value also changes the type arguments of the step around it.
    [InlineData("Wrap(Ok({V})).Map(s => \"m\" + s)", "Id.Size(1)")]
    // Queries
    [InlineData("(from i in Load(Id) select {V}).Map(s => \"m\" + s)", "i.Size(1)")]
    [InlineData("(from i in Load(Id) from j in Load(i) select {V}).Map(s => \"m\" + s)", "j.Size(1)")]
    [InlineData("(from i in Load(Id) let s = {V} select s).Map(s => \"m\" + s)", "i.Size(1)")]
    [InlineData("from i in Load(Id) let s = {V} from r in Wrap(Ok(s)) from n in Num(i) select n + r", "i.Size(1)")]
    // Resources and the arguments that a step takes before a child
    [InlineData("Provide(Num(Id), {V})", "Id.Size(1)")]
    [InlineData("Before({V}, Num(1))", "Id.Size(1)")]
    [InlineData("BeforeObject({V}, Num(1))", "Id.Size(1)")]
    // The items of a loop
    [InlineData("ForEach(new[] { Id }, x => Ok({V})).Map(x => string.Join(\",\", x))", "x.Size(1)")]
    // The branches of a conditional
    [InlineData("Id > 1 ? Ok({V}).Map(s => \"m\" + s) : Num(0)", "Id.Size(1)")]
    // C# binds the call around the value, so an error in another call does not hide the change.
    [InlineData("Before({V}, Num(\"x\"))", "Id.Size(1)")]
    [InlineData("Load(Id).Map(i => {V}).Then(s => Num(\"x\"))", "i.Size(1)")]
    [InlineData("Load(Id).Then(i => Ok({V})).Then(s => Num(\"x\"))", "i.Size(1)")]
    [InlineData("from i in Load(Id) let s = {V} from r in Num(\"x\") select r + s", "i.Size(1)")]
    [InlineData("(Id > 1 ? Ok({V}) : Load(\"x\")).Map(s => \"m\" + s)", "Id.Size(1)")]
    [InlineData("WhenAll(Ok({V}), ForEach(new[] { 1 }, x => Num(\"x\"))).Map((a, b) => \"m\" + a)", "Id.Size(1)")]
    // Only the outer call has the error.
    [InlineData("Sized(Ok({V}), \"x\").Map(s => \"m\" + s)", "Id.Size(1)")]
    [InlineData("Sized(Load(Id).Map(i => {V}), \"x\").Map(s => \"m\" + s)", "i.Size(1)")]
    [InlineData("Sized(Provide(Num(1), {V}), \"x\")", "Id.Size(1)")]
    [InlineData("Sized(from i in Load(Id) let s = {V} select s, \"x\").Map(s => \"m\" + s)", "i.Size(1)")]
    public async Task Analyze_Should_RejectTheValueOnce_When_ItsTypeChanged(string plan, string value)
    {
        foreach (var (generated, type) in new[] { (Long, "long"), (Short, "short") })
        {
            await AssertRejectsAsync(
                plan,
                value,
                generated,
                $"The value has the type '{type}', but Foam read it as 'int'",
                $"Cast the value to '{type}', or to 'int' to keep the type that Foam read.");
        }
    }

    [Fact]
    public Task Analyze_Should_RejectTheTuple_When_TheTypeOfAnElementChanged()
        => AssertRejectsAsync(
            "Ok({V}).Map(t => \"m\" + t.Item1)",
            "(Id.Size(1), 2)",
            Long,
            "The value has the type '(long, int)', but Foam read it as '(int, int)'",
            "Cast the value to '(long, int)', or to '(int, int)' to keep the type that Foam read.");

    [Theory]
    [InlineData("Ok({V}).Map(f => \"m\" + f())", "() => Id.Size(1)", "System.Func<long>", "System.Func<int>")]
    [InlineData(
        "ParallelForEach({V}, x => Slow(1)).Map(x => string.Join(\",\", x))",
        "Id.Many(1)",
        "long[]",
        "System.Collections.Generic.IEnumerable<int>")]
    [InlineData("Provide(Num(Id), {V})", "new[] { Id.Size(1) }", "long[]", "int[]")]
    [InlineData(
        "ForEach({V}, x => Text(\"\" + x)).Map(x => string.Join(\",\", x))",
        "Id.Many(1)",
        "long[]",
        "System.Collections.Generic.IEnumerable<int>")]
    [InlineData(
        "ForEach({V}, x => Num(1)).Map(x => string.Join(\",\", x))",
        "new[] { Id.Size(1) }",
        "long[]",
        "System.Collections.Generic.IEnumerable<int>")]
    [InlineData(
        "from i in Load(Id) let xs = {V} from r in ForEach(xs, x => Num(1)) select string.Join(\",\", r)",
        "i.Many(1)",
        "long[]",
        "int[]")]
    [InlineData(
        "Sized(ForEach({V}, x => Num(1)), \"x\").Map(x => string.Join(\",\", x))",
        "Id.Many(1)",
        "long[]",
        "System.Collections.Generic.IEnumerable<int>")]
    [InlineData(
        "from xs in Ok({V}) from r in ForEach(xs, x => Text(\"\" + x)) select string.Join(\",\", r)",
        "new[] { Id.Size(1) }",
        "long[]",
        "int[]")]
    public Task Analyze_Should_RecommendTheOperand_When_TheNewTypeDoesNotConvert(
        string plan,
        string value,
        string type,
        string planned)
        => AssertRejectsAsync(
            plan,
            value,
            Long,
            $"The value has the type '{type}', but Foam read it as '{planned}'",
            $"Cast the value to '{type}', or cast the operand that changed.");

    [Theory]
    [InlineData("Load(Id).Map(i => {V}).Map(p => \"p\" + Look.At(p))", "i.Price(1)")]
    [InlineData("Load(Id).Map(i => {V}).Then(p => Text(Look.At(p)))", "i.Price(1)")]
    [InlineData("from i in Load(Id) let p = {V} from r in Text(Look.At(p)) select r", "i.Price(1)")]
    [InlineData("from i in Load(Id) from p in Ok({V}) from r in Text(Look.At(p)) select r", "i.Price(1)")]
    [InlineData("Using(Ok({V}), p => Text(Look.At(p)))", "Id.Price(1)")]
    public Task Analyze_Should_RejectTheValue_When_LaterCodeSelectsAnotherOverload(string plan, string value)
        => AssertRejectsAsync(
            plan,
            value,
            Cents,
            "The value has the type 'App.Cents', but Foam read it as 'App.IAmount'",
            "Cast the value to 'App.Cents', or to 'App.IAmount' to keep the type that Foam read.");

    [Theory]
    [InlineData("ForEach({V}, p => Text(Look.At(p))).Map(x => string.Join(\",\", x))")]
    [InlineData("ParallelForEach({V}, p => Slow(1)).Map(x => string.Join(\",\", x))")]
    public Task Analyze_Should_RejectTheSource_When_ItsNewTypeConvertsToTheTypeOfThePlan(string plan)
        => AssertRejectsAsync(
            plan,
            "new[] { Id.Price(1) }",
            Cents,
            "The value has the type 'App.Cents[]', but Foam read it as "
                + "'System.Collections.Generic.IEnumerable<App.IAmount>'",
            "Cast the value to 'App.Cents[]', or to 'System.Collections.Generic.IEnumerable<App.IAmount>' to keep the "
                + "type that Foam read.");

    [Theory]
    // The source of a loop
    [InlineData("ForEach(new[] { 1, 2 }, x => Num(\"x\")).Map(x => string.Join(\",\", x))", "CS1503")]
    [InlineData("ForEach(Id.Many(1), x => Num(x.Foo)).Map(x => string.Join(\",\", x))", "CS1061")]
    [InlineData("ForEach(Id.Many(1), x => Num()).Map(x => string.Join(\",\", x))", "CS7036")]
    [InlineData("ForEach((Id.Many(1)), x => Num(\"x\")).Map(x => string.Join(\",\", x))", "CS1503")]
    [InlineData("ForEach(Id > 1 ? Id.Many(1) : Id.Many(2), x => Num(\"x\")).Map(x => string.Join(\",\", x))", "CS1503")]
    [InlineData("ForEach(new[] { Id.Price(1) }, x => Num(\"x\")).Map(x => string.Join(\",\", x))", "CS1503")]
    [InlineData("ParallelForEach(Id.Many(1), x => Slow(\"x\")).Map(x => string.Join(\",\", x))", "CS1503")]
    [InlineData(
        "from i in Load(Id) let xs = i.Many(1) from r in ForEach(xs, x => Num(\"x\")) select string.Join(\",\", r)",
        "CS1503")]
    [InlineData("from e in GetErrors() from r in ForEach(e, x => Num(\"x\")) select string.Join(\",\", r)", "CS1503")]
    [InlineData(
        "ForEach(Id.Many(1), x => ForEach(new[] { 1 }, y => Num(\"x\")).Map(y => \"a\"))"
            + ".Map(x => string.Join(\",\", x))",
        "CS1503")]
    // The other places
    [InlineData("Using(Ok(Id.Price(1)), p => Num(\"x\"))", "CS1503")]
    [InlineData("Before(Id.Size(1), Num(\"x\"))", "CS1503")]
    [InlineData("Before<string>(Id.Size(1), Load(1))", "CS1503")]
    [InlineData("Before(Id.Size(1), Num())", "CS7036")]
    [InlineData("Sized(Ok(Id.Size(1)), \"x\").Map(s => \"m\" + s)", "CS1503")]
    [InlineData("Sized(Provide(Num(1), Id.Size(1)), \"x\")", "CS1503")]
    [InlineData("Load(Id).Map(i => i.Size(1)).Map(s => s.Foo)", "CS1061")]
    [InlineData("Load(Id).Then(i => Ok(i.Size(1))).Then(s => Num(\"x\"))", "CS1503")]
    [InlineData("(Id > 1 ? Ok(Id.Size(1)) : Load(\"x\")).Map(s => \"m\" + s)", "CS1503")]
    public Task Analyze_Should_LeaveTheErrorToCSharp_When_NoTypeChanged(string plan, string error)
        => AssertOnlyCSharpRejectsAsync(plan, "", error);

    // The value is reported once C# binds the call.
    [Theory]
    [InlineData("ForEach(Id.Many(1), x => Num(\"x\")).Map(x => string.Join(\",\", x))")]
    [InlineData("Before<string>(Id.Size(1), Load(1))")]
    public Task Analyze_Should_LeaveTheErrorToCSharp_When_ItKeepsTheCallFromBinding(string plan)
        => AssertOnlyCSharpRejectsAsync(plan, Long, "CS1503");

    [Theory]
    [InlineData("WhenAll(Load(Id), Load(1)).Map((a, b) => {V}).Map(s => \"m\" + s)", "a.Size(1) + b")]
    // The other results of the block convert to the new type.
    [InlineData("Load(Id).Map(i => { if (i > 1) { return 0; } return {V}; }).Map(s => \"m\" + s)", "i.Size(1)")]
    public Task Analyze_Should_RejectTheValue_When_ItsOperandGivesItTheNewType(string plan, string value)
        => AssertRejectsAsync(
            plan,
            value,
            Long,
            "The value has the type 'long', but Foam read it as 'int'",
            "Cast the value to 'long', or to 'int' to keep the type that Foam read.");

    [Theory]
    [InlineData("Load(Id).Map(i => {V}).Then(Num(1))", "i.Size(1)")]
    [InlineData("Provide(Num(Id), {V})", "Id.Size(1)")]
    // C# selects between the two steps at run time.
    [InlineData("Tag({V}, Num(1))", "Id.Size(1)")]
    public Task Analyze_Should_RejectTheValue_When_ItBecameDynamic(string plan, string value)
        => AssertRejectsAsync(
            plan,
            value,
            Dynamic,
            "The value has the type 'dynamic', but Foam read it as 'int'",
            "Cast the value to 'int'.");

    [Theory]
    [InlineData("Id.Size(1) switch { 5 => Num(1), var x => Text(\"\" + x) }", "long")]
    [InlineData("Id.Size(1) switch { var x when x > 90 => Text(\"\" + x), var x => Text(\"a\" + x) }", "long")]
    [InlineData("Id.Size(1) is var x && x > 1 ? Text(\"\" + x) : Num(0)", "long")]
    [InlineData("Id.Size(1) is { } x ? Text(\"\" + x) : Num(0)", "long")]
    [InlineData("(Id.Size(1), Id) is (var x, 5) ? Text(\"\" + x) : Num(0)", "long")]
    [InlineData("Id.Out(1, out var x) ? Text(\"\" + x) : Num(0)", "long")]
    [InlineData("Id.Many(1) is [var x, ..] ? Text(\"\" + x) : Num(0)", "long")]
    [InlineData("Load(Id).Then(i => i.Size(1) is var x && x > 1 ? Text(\"\" + x) : Text(\"b\"))", "long")]
    [InlineData("Id.Size(1) is var x && x > 1 ? Text(\"\" + x) : Num(0)", "short")]
    [InlineData("Id.Many(1) is [var x, ..] ? Text(\"\" + x) : Num(0)", "short")]
    public async Task Analyze_Should_RejectTheVariable_When_ABranchReadsIt(string plan, string type)
    {
        // act
        var run = Run(plan, type == "long" ? Long : Short);

        // assert
        var issues = await run.AnalyzeAsync();
        Assert.Empty(run.GeneratorDiagnostics);
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM206", DiagnosticSeverity.Error, "x"), (issue.Id, issue.Severity, Read(issue)));
        Assert.Contains(
            $"The variable has the type '{type}', but Foam read it as 'int' before the generated code existed. "
                + $"Cast the value that the variable reads to '{type}', or declare the variable as '{type}'. See ",
            issue.GetMessage());
    }

    [Fact]
    public async Task Analyze_Should_RejectOnlyTheVariable_When_ItMakesTheConditionDynamic()
    {
        // act
        var run = Run("Id.Size(1) is var x && x > 1 ? Text(\"\" + x) : Num(0)", Dynamic);

        // assert
        var issue = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal(("FOAM206", "x"), (issue.Id, Read(issue)));
        Assert.Contains(
            "The variable has the type 'dynamic', but Foam read it as 'int' before the generated code existed. "
                + "Cast the value that the variable reads to 'int'. See ",
            issue.GetMessage());
    }

    [Theory]
    // What the messages recommend.
    [InlineData("Load(Id).Map(i => (int)i.Size(1)).Map(s => \"m\" + s)", Long)]
    [InlineData("Load(Id).Map(i => (long)i.Size(1)).Map(s => \"m\" + s)", Long)]
    [InlineData("Load(Id).Map(i => { if (i > 1) { return 0; } return (int)i.Size(1); }).Map(s => \"m\" + s)", Long)]
    [InlineData("Load(Id).Map(i => (int)i.Size(1)).Map(s => \"m\" + s)", Short)]
    [InlineData("Load(Id).Map(i => (short)i.Size(1)).Map(s => \"m\" + s)", Short)]
    [InlineData("Ok(((long, int))(Id.Size(1), 2)).Map(t => \"m\" + t.Item1)", Long)]
    [InlineData("Load(Id).Map(i => (Cents)i.Price(1)).Map(p => \"p\" + Look.At(p))", Cents)]
    [InlineData("Ok((System.Func<long>)(() => Id.Size(1))).Map(f => \"m\" + f())", Long)]
    [InlineData("Provide(Num(Id), (long[])new[] { Id.Size(1) })", Long)]
    [InlineData("Wrap(Ok((long)Id.Size(1))).Map(s => \"m\" + s)", Long)]
    [InlineData("(long)Id.Size(1) is var x && x > 1 ? Text(\"\" + x) : Num(0)", Long)]
    [InlineData("Load(Id).Map(i => (int)i.Size(1)).Then(s => Num(s))", Dynamic)]
    [InlineData("Ok((int)Id.Size(1)).Map(s => \"m\" + s)", Long)]
    [InlineData("Provide(Num(Id), (int)Id.Size(1))", Dynamic)]
    [InlineData("Ok(((int)Id.Size(1), 2)).Map(t => \"m\" + t.Item1)", Long)]
    [InlineData("Wrap(Ok((int)Id.Size(1))).Map(s => \"m\" + s)", Long)]
    [InlineData("(from i in Load(Id) select (int)i.Size(1)).Map(s => \"m\" + s)", Long)]
    [InlineData("Provide(Num(Id), (int)Id.Size(1))", Long)]
    [InlineData("Provide(Num(Id), new[] { (int)Id.Size(1) })", Long)]
    [InlineData("Before((int)Id.Size(1), Num(1))", Long)]
    [InlineData("BeforeObject((int)Id.Size(1), Num(1))", Short)]
    [InlineData("ForEach((long[])Id.Many(1), x => Text(\"\" + x)).Map(x => string.Join(\",\", x))", Long)]
    [InlineData("ForEach(new[] { (int)Id.Size(1) }, x => Text(\"\" + x)).Map(x => string.Join(\",\", x))", Long)]
    [InlineData("Load(Id).Map(i => (IAmount)i.Price(1)).Map(p => \"p\" + Look.At(p))", Cents)]
    [InlineData("(int)Id.Size(1) is var x && x > 1 ? Text(\"\" + x) : Num(0)", Long)]
    [InlineData("(int)Id.Size(1) is var x && x > 1 ? Text(\"\" + x) : Num(0)", Dynamic)]
    [InlineData("Ok(() => (int)Id.Size(1)).Map(f => \"m\" + f())", Long)]
    [InlineData("Using(Ok((IAmount)Id.Price(1)), p => Text(Look.At(p)))", Cents)]
    [InlineData("Id.Size(1) is long x ? Text(\"\" + x) : Num(0)", Long)]
    [InlineData("Id.Out(1, out long x) ? Text(\"\" + x) : Num(0)", Long)]
    [InlineData("Id.Many(1) is [long x, ..] ? Text(\"\" + x) : Num(0)", Long)]
    // The type of the result stays the same.
    [InlineData("Load(Id).Map(i => \"\" + i.Size(1))", Long)]
    [InlineData("Load(Id).Map<int, int>(i => i.Size(1)).Map(s => \"m\" + s)", Short)]
    [InlineData("Ok<int>(Id.Size(1)).Map(s => \"m\" + s)", Short)]
    [InlineData("Ok<IAmount>(Id.Price(1)).Map(p => Look.At(p))", Cents)]
    [InlineData("Text(\"\" + Id.Size(1))", Long)]
    [InlineData("Num(Id.Size(1))", Short)]
    // No branch reads the variable.
    [InlineData("Id.Size(1) is var x && x > 1 ? Num(1) : Num(0)", Long)]
    [InlineData("Id.Size(1) switch { 5 => Num(1), _ => Num(0) }", Long)]
    // The plan writes these types in another way than the code.
    [InlineData("Load(Id).Map(i => (Left: i, Right: \"a\")).Map(t => t.Right + t.Left)", "")]
    [InlineData("from i in Load(Id) let t = (Left: i, Right: Name) from r in Num(t.Left) select r + t.Right", "")]
    [InlineData("(Left: Id, Right: Name) is var x ? Text(x.Right) : Num(x.Left)", "")]
    [InlineData("Load(Id).Map(i => Name).Map(n => \"n\" + n)", "")]
    [InlineData("Ok<IAmount>(new Cents(Id)).Map(p => Look.At(p))", "")]
    [InlineData("Load(Id).Map(i => new { Size = i }.Size).Map(s => \"m\" + s)", "")]
    [InlineData("Get.Dynamic(Id) is int x ? Num(x) : Num(0)", "")]
    [InlineData(
        "ForEach(new System.Collections.Generic.List<int> { Id }, x => Num(x)).Map(x => string.Join(\",\", x))",
        "")]
    [InlineData("LoseText(Id).OrElse(e => e switch { Gone g => Num(g.Id), _ => Num(0) })", "")]
    [InlineData(
        "LoseText(Id).MapError(e => new Other(Id)).OrElse(e => e switch { Other o => Num(o.Id), _ => Num(0) })",
        "")]
    public async Task Run_Should_GiveTheValueOfCSharp_When_TheTypeOfThePlanIsRight(string plan, string generated)
    {
        // act
        var run = Run(plan, generated);

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        foreach (var id in new[] { 1, 5 })
        {
            await AuthoredResult.AssertSameAsync<string>(run.Output, "App.Run", id);
        }
    }

    private static async Task AssertRejectsAsync(
        string plan,
        string value,
        string generated,
        string found,
        string advice)
    {
        // act
        var run = Run(plan.Replace("{V}", value, StringComparison.Ordinal), generated);

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var issue = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal(("FOAM206", DiagnosticSeverity.Error, value), (issue.Id, issue.Severity, Read(issue)));
        Assert.Equal(
            $"'{value}' in 'global::App.Run' binds to the wrong operation. {found} before the generated "
                + $"code existed. {advice} See "
                + "https://chillicream.com/docs/foam/diagnostics/foam206 or docs/diagnostics/foam206.md in the Foam "
                + "package.",
            issue.GetMessage());
    }

    private static async Task AssertOnlyCSharpRejectsAsync(string plan, string generated, string error)
    {
        // act
        var run = Run(plan, generated);

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Contains(run.Output.SyntaxTrees, static tree => tree.ToString().Contains("__FoamSharedPlan"));
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(
            error,
            Assert
                .Single(
                    run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
                    issue =>
                        issue.Severity == DiagnosticSeverity.Error
                        && run.Input.ContainsSyntaxTree(issue.Location.SourceTree))
                .Id);
    }

    private static string Read(Diagnostic issue)
        => issue
            .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(issue.Location.SourceSpan);

    private static RunResult Run(string plan, string generated)
    {
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static App.SExtensions;
            using static App.TextStepsExtensions;
            using static Foam.Flow;

            namespace App;

            public sealed record Gone(int Id);
            public sealed record Other(int Id);
            public interface IAmount : System.IDisposable;
            public sealed record Cents(int Value) : IAmount { public void Dispose() { } }
            public static class Look
            {
                public static string At(IAmount value) => "amount";
                public static string At(Cents value) => "cents";
            }
            public static class Get { public static dynamic Dynamic(int id) => id; }
            public static partial class S
            {
                [Step] public partial record Num(int Id) { private string Execute() => "n" + Id; }
                [Step] public partial record Text(string? Value) { private string Execute() => "t" + Value; }
                [Step] public partial record Load(int Id) { private int Execute() => Id; }
                [Step] public partial record LoseOne(int Id) { private Result<int> Execute() => Error(new Gone(Id)); }
                [Step] public partial record LoseText(int Id) { private Result<string> Execute() => Error(new Gone(Id)); }
                [Step] public partial record GetErrors
                {
                    private System.Collections.Generic.List<S.LoseOne.Error> Execute() => [new Gone(1)];
                }
                [Step] public partial record Slow(int Id)
                {
                    private async System.Threading.Tasks.ValueTask<string> Execute()
                    {
                        await System.Threading.Tasks.Task.Yield();
                        return "w" + Id;
                    }
                }
                [Step] public partial record Wrap<T>(IStep<T> Next) { private IStep<T> Execute() => Next; }
                [Step] public partial record Before<T>(long Size, IStep<T> Next) { private IStep<T> Execute() => Next; }
            }
            public static partial class TextSteps
            {
                [Step] public partial record Tag(int Size, IStep<string> Next) { private IStep<string> Execute() => Next; }
            }
            public static partial class S
            {
                [Step] public partial record Tag<T>(int Size, IStep<T> Next) { private IStep<T> Execute() => Next; }
                [Step] public partial record Sized<T>(IStep<T> Next, int Size) { private IStep<T> Execute() => Next; }
                [Step] public partial record BeforeObject<T>(object Size, IStep<T> Next)
                {
                    private IStep<T> Execute() => Next;
                }
            }
            public static partial class Late
            {
                public static int Size(this int id, object value) => id + 10;
                public static int[] Many(this int id, object value) => [id, 2];
                public static bool Out(this int id, object value, out int size) { size = 5; return true; }
                public static IAmount Price(this int id, object value) => new Cents(id);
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

        var run = test.Run(allowAuthoredErrors: true);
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
