using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Compiles the same body as a composition and as plain C#, where <c>B</c> declares each step as a method. Both must
/// give the same value and call the same members, which log themselves, in the same order.
/// </summary>
public sealed class DynamicOverloadTests
{
    [Theory]
    // A pattern that writes object declares an object, whatever value reaches it.
    [InlineData("D() is object x ? Take((int)Kind(x)) : Take(-1)", "1000 Do")]
    [InlineData("D() is object { } x ? Take((int)Kind(x)) : Take(-1)", "1000 Do")]
    [InlineData("D() is not object x ? Take(-1) : Take((int)Kind(x))", "1000 Do")]
    [InlineData("D() switch { null => Take(-1), object x => Take((int)Kind(x)) }", "1000 Do")]
    [InlineData("D() switch { object x when Text != null => Take((int)Kind(x)), _ => Take(-1) }", "1000 Do")]
    [InlineData("In is object x ? Take((int)Kind(x)) : Take(-1)", "1000 o")]
    [InlineData("D() is object x && Text != null ? Take((int)Kind(x)) : Take(-1)", "1000 Do")]
    [InlineData("(D(), 1) is (object x, _) ? Take((int)Kind(x)) : Take(-1)", "1000 Do")]
    [InlineData("Pair() is { A: object x } ? Take((int)Kind(x)) : Take(-1)", "1000 Po")]
    [InlineData("Lst() is [object x, ..] ? Take((int)Kind(x)) : Take(-1)", "1000 Lo")]
    [InlineData("Lst() is List<object?> l ? Take((int)Kind(l[0])) : Take(-1)", "1000 Lo")]
    [InlineData("D() is object x ? (x == null ? Take(0) : Take((int)Kind(x))) : Take(-1)", "1000 Do")]
    [InlineData("(D(), 1) is var (x, _) ? Take((int)Kind(x)) : Take(-1)", "2004 Dn")]
    [InlineData("((object?)D(), (1, 2)) is var (x, (y, _)) ? Take((int)Kind(x) + y) : Take(-1)", "1001 Do")]
    // The parameter of a lambda has the type that the call or the lambda gives it, not that of the source.
    [InlineData("Val<dynamic?>((object?)D()).Then<object?, int>((object? x) => Take((int)Kind(x)))", "1000 Do")]
    [InlineData("Val<dynamic?>((object?)D()).Then<object?, int>(x => Take((int)Kind(x)))", "1000 Do")]
    [InlineData("Val<dynamic?>((object?)D()).Map<object?, int>((object? x) => (int)Kind(x))", "1000 Do")]
    [InlineData("Val<dynamic?>((object?)D()).Map<object?, int>(x => (int)Kind(x))", "1000 Do")]
    [InlineData("Obj((object?)D()).Then<dynamic?, int>(x => Take((int)Kind(x)))", "2004 Dn")]
    [InlineData("Obj((object?)D()).Map<dynamic?, int>(x => (int)Kind(x))", "2004 Dn")]
    [InlineData("ObjL((object?)D()).Then<List<object?>, int>((List<dynamic?> l) => Take((int)Kind(l[0])))", "2004 Dn")]
    [InlineData("Val(Lst()).Then<List<object?>, int>(l => Ok(l).Then(k => Take((int)Kind(k[0]))))", "1000 Lo")]
    [InlineData(
        "Val(Lst()).Then<List<object?>, int>(l => from k in Ok(l) from z in Take((int)Kind(k[0])) select z)",
        "1000 Lo")]
    // The arm of a switch gives the variable on without a warning.
    [InlineData("D() switch { var x => TakeO((object?)x) }", "1000 Do")]
    [InlineData("D() switch { int i => Take(i), var x => TakeO((object?)x) }", "4 D")]
    [InlineData("In switch { var x when Number > 3 => TakeO((object?)x), _ => Take(-2) }", "1000 o")]
    [InlineData("Pair() switch { (var x, var y) when Number > 3 => TakeO((object?)x), _ => Take(-2) }", "1000 Po")]
    [InlineData("Number switch { 7 when Try(out var x) => TakeO((object?)x), _ => Take(1) }", "1000 Oo")]
    public async Task Generate_Should_CallTheMembersOfPlainCSharp_When_AValueIsDynamic(string body, string expected)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System; using System.Collections.Generic; using System.Threading.Tasks; using Foam;
            public static class Host
            {
                public static async Task<string[]> Run()
                {
                    var plan = A.Report.Plan;
                    var step = new A.Report(4, "four", 7);
                    return
                    [
                        await Log(() => new(new B.Report(4, "four", 7).Run())),
                        await Log(async () => (await StepRuntime.Default.RunAsync(plan, step, default)).Value),
                        await Log(async () => (await StepRuntime.Default.RunAsync(plan.RewriteWithoutCompiledMethods(), step, default)).Value)
                    ];
                }
                private static async Task<string> Log(Func<ValueTask<int>> run)
                {
                    Source.Calls = "";
                    var value = await run();
                    return value + " " + Source.Calls;
                }
            }
            public static class Source
            {
                public static string Calls = "";
                public static dynamic? D() { Calls += "D"; return 4; }
                public static (dynamic? A, int B) Pair() { Calls += "P"; return (4, 1); }
                public static List<dynamic?> Lst() { Calls += "L"; return new() { 4, 1 }; }
                public static bool Try(out dynamic? result) { Calls += "O"; result = 4; return true; }
                public static int Kind(object? value) { Calls += "o"; return 1000; }
                public static int Kind(int value) { Calls += "n"; return 2000 + value; }
            }
            namespace A
            {
                using static Foam.Flow; using static A.SExtensions; using static Source;
                public static partial class S
                {
                    [Step] public partial record Take(int Value) { private int Execute() => Value; }
                    [Step] public partial record TakeO(object? Value) { private int Execute() => Kind(Value); }
                    [Step] public partial record Val<T>(T Value) { private T Execute() => Value; }
                    [Step] public partial record Obj(object? Value) { private object? Execute() => Value; }
                    [Step] public partial record ObjL(object? Value) { private List<object?> Execute() => new() { Value, 1 }; }
                }
                [Step] public partial record Report(dynamic? In, string? Text, int Number)
                {
                    private IStep<int> Execute() => {{body}};
                }
            }
            namespace B
            {
                using static B.Calls; using static Source;
                public sealed record Call<T>(T Value);
                public static class Calls
                {
                    public static Call<int> Take(int value) => new(value);
                    public static Call<int> TakeO(object? value) => new(Kind(value));
                    public static Call<T> Val<T>(T value) => new(value);
                    public static Call<T> Ok<T>(T value) => new(value);
                    public static Call<object?> Obj(object? value) => new(value);
                    public static Call<List<object?>> ObjL(object? value) => new(new List<object?> { value, 1 });
                    public static Call<R> Then<T, R>(this Call<T> call, Func<T, Call<R>> next) => next(call.Value);
                    public static Call<R> Map<T, R>(this Call<T> call, Func<T, R> next) => new(next(call.Value));
                    public static Call<R> SelectMany<T, M, R>(this Call<T> call, Func<T, Call<M>> next, Func<T, M, R> select)
                        => new(select(call.Value, next(call.Value).Value));
                }
                public sealed record Report(dynamic? In, string? Text, int Number)
                {
                    private Call<int> Execute() => {{body}};
                    public int Run() => Execute().Value;
                }
            }
            """);
        foreach (
            var type in new[]
            {
                typeof(System.Runtime.CompilerServices.DynamicAttribute),
                typeof(Microsoft.CSharp.RuntimeBinder.Binder)
            })
        {
            test.AddReference(MetadataReference.CreateFromFile(type.Assembly.Location));
        }

        // act
        var outcomes = await RunAsync(test.Run());

        // assert
        Assert.Equal([expected, expected, expected], outcomes);
    }

    [Theory]
    [InlineData("@dynamic", "Child.Then(x => Val(x))")]
    [InlineData("@dynamic", "Child.Then((@dynamic x) => Val<@dynamic>(x))")]
    [InlineData("@dynamic", "Child.Then(x => x is var y ? Val<@dynamic>(y) : Val<@dynamic>(x))")]
    [InlineData("@dynamic", "Child.Then(x => Text != null ? Val<@dynamic>(x) : Val(x))")]
    [InlineData("dynamic", "Child.Then(x => Val(x))")]
    [InlineData("dynamic", "Child.Then(x => x is var y ? Val<dynamic>(y) : Val<dynamic>(x))")]
    public async Task Generate_Should_GiveTheValue_When_ATypeParameterIsNamedDynamic(string name, string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System.Threading.Tasks; using Foam; using static SExtensions;
            public static class Host
            {
                public static async Task<string[]> Run()
                {
                    var plan = Top.Plan;
                    var walked = plan.RewriteWithoutCompiledMethods();
                    return
                    [
                        (await StepRuntime.Default.RunAsync(plan, new Top(4), default)).Value.ToString(),
                        (await StepRuntime.Default.RunAsync(walked, new Top(4), default)).Value.ToString()
                    ];
                }
            }
            public static partial class S
            {
                [Step] public partial record Take(int Value) { private int Execute() => Value; }
                [Step] public partial record Val<T>(T Value) { private T Execute() => Value; }
                [Step] public partial record Report<{{name}}>(IStep<{{name}}> Child, string? Text)
                {
                    private IStep<{{name}}> Execute() => {{body}};
                }
            }
            [Step] public partial record Top(int Number) { private IStep<int> Execute() => Report(Take(Number), "four"); }
            """);

        // act
        var outcomes = await RunAsync(test.Run());

        // assert
        Assert.Equal(["4", "4"], outcomes);
    }

    private static async Task<string[]> RunAsync(RunResult run)
    {
        run.AssertValid();
        using var image = new MemoryStream();
        var emission = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emission.Success, string.Join(Environment.NewLine, emission.Diagnostics));
        image.Position = 0;
        var context = new AssemblyLoadContext(nameof(DynamicOverloadTests), isCollectible: true);
        try
        {
            var host = context.LoadFromStream(image).GetType("Host", throwOnError: true)!;
            return await (Task<string[]>)host.GetMethod("Run")!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }
    }
}
