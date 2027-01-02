using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class DynamicValueTests
{
    [Theory]
    // A pattern variable, also one that names a part of the value.
    [InlineData("Read(4) is var t ? S.Take((int)t) : S.Take(1)", "Read(4) is var t ? (int)t : 1")]
    [InlineData("Read(4) is { } t ? S.Take((int)t + 1) : S.Take(1)", "Read(4) is { } t ? (int)t + 1 : 1")]
    [InlineData(
        "Read(4) is var t && t is var u ? S.Take((int)u) : S.Take(1)",
        "Read(4) is var t && t is var u ? (int)u : 1")]
    [InlineData("Pair is (var a, var b) ? S.Take((int)a + b) : S.Take(1)", "(int)Pair.A + Pair.B")]
    [InlineData("Pair is { A: var a } ? S.Take((int)a) : S.Take(1)", "(int)Pair.A")]
    [InlineData("Items is [var first, ..] ? S.Take((int)first) : S.Take(1)", "(int)Items[0]")]
    [InlineData(
        "Pair switch { (var a, var b) when a > 9 => S.Take(b), (var a, _) => S.Take((int)a) }",
        "Pair switch { (var a, var b) when a > 9 => b, (var a, _) => (int)a }")]
    // A condition, also one that reads a value from a generated factory.
    [InlineData("Read(4) > 3 ? S.Take(2) : S.Take(1)", "Read(4) > 3 ? 2 : 1")]
    [InlineData("!(Value > 3) ? S.Take(2) : S.Take((int)Value)", "!(Value > 3) ? 2 : (int)Value")]
    [InlineData(
        "Text != null && Value > 3 ? S.Take(Text!.Length) : S.Take(1)",
        "Text != null && Value > 3 ? Text!.Length : 1")]
    [InlineData(
        "from r in S.ReadRow(4) from x in (r.Any > 3 ? S.Take((int)r.Any) : S.Take(9)) select x",
        "Value > 3 ? (int)Value : 9")]
    [InlineData(
        "S.Fail().OrElse(e => Value > 3 ? S.Take((int)Value) : S.Take(1))",
        "Value > 3 ? (int)Value : 1")]
    // The result of a generic step.
    [InlineData("S.Give<dynamic>(4).Then(x => S.Take((int)(x + 1)))", "(int)(Value + 1)")]
    [InlineData("S.Give<dynamic>(4).Then(x => x > 3 ? S.Take((int)x) : S.Take(1))", "(int)Value")]
    [InlineData(
        "from x in S.Give<dynamic>(4) from y in S.Take((int)x) select y + (int)x",
        "(int)(Value + Value)")]
    [InlineData(
        "Flow.ForEach(Numbers, i => S.Give<dynamic>(i).Then(x => S.Take((int)(x + 1)))).Map(all => all.Length)",
        "Numbers.Length")]
    // A lambda parameter.
    [InlineData("S.Box(4).Then<object, int>((dynamic x) => S.Take((int)(x + 1)))", "(int)(Value + 1)")]
    [InlineData(
        "S.Box(4).Then<object, int>((dynamic x) => x > 3 ? S.Take((int)x) : S.Take(1))",
        "(int)Value")]
    [InlineData(
        "S.Box(4).Then<object, int>((dynamic x) => x is var t ? S.Take((int)(t + 1)) : S.Take(1))",
        "(int)(Value + 1)")]
    [InlineData(
        "S.Box(4).Then<object, int>((dynamic x) => Text != null && x > 3 ? S.Take(Text!.Length) : S.Take(1))",
        "Text!.Length")]
    [InlineData("S.Box(4).Map<object, int>((dynamic x) => x)", "(int)Value")]
    // A variable that C# declares as an object, though the value is dynamic. The two select another overload.
    [InlineData(
        "Read(4) is object x ? S.Take((int)Kind(x)) : S.Take(1)",
        "Read(4) is object x ? (int)Kind(x) : 1")]
    [InlineData(
        "Read(4) is not object x ? S.Take(1) : S.Take((int)Kind(x))",
        "Read(4) is not object x ? 1 : (int)Kind(x)")]
    [InlineData(
        "Read(4) switch { null => S.Take(1), object x => S.Take((int)Kind(x)) }",
        "Read(4) switch { null => 1, object x => (int)Kind(x) }")]
    [InlineData(
        "(Read(4), 1) is (object x, _) ? S.Take((int)Kind(x)) : S.Take(1)",
        "(Read(4), 1) is (object x, _) ? (int)Kind(x) : 1")]
    [InlineData(
        "Pair is { A: object x } ? S.Take((int)Kind(x)) : S.Take(1)",
        "Pair is { A: object x } ? (int)Kind(x) : 1")]
    [InlineData(
        "Items is [object x, ..] ? S.Take((int)Kind(x)) : S.Take(1)",
        "Items is [object x, ..] ? (int)Kind(x) : 1")]
    [InlineData(
        "Read(4) is object and var x ? S.Take((int)Kind(x)) : S.Take(1)",
        "Read(4) is object and var x ? (int)Kind(x) : 1")]
    [InlineData(
        "(Read(4), 1) is var (x, _) ? S.Take((int)Kind(x)) : S.Take(1)",
        "(Read(4), 1) is var (x, _) ? (int)Kind(x) : 1")]
    [InlineData(
        "((object)Read(4), 1) is var (x, _) ? S.Take((int)Kind(x)) : S.Take(1)",
        "((object)Read(4), 1) is var (x, _) ? (int)Kind(x) : 1")]
    [InlineData(
        "((object?)Read(4), 1) is var (x, _) ? S.Take((int)Kind(x)) : S.Take(1)",
        "Kind((object)Value)")]
    [InlineData(
        "Read(4) is object x ? (x, 1) is var (y, _) ? S.Take((int)Kind(y)) : S.Take(1) : S.Take(2)",
        "Kind((object)Value)")]
    [InlineData(
        "Items is List<object> l ? S.Take((int)Kind(l[0])) : S.Take(1)",
        "Items is List<object> l ? (int)Kind(l[0]) : 1")]
    [InlineData(
        "Read(4) is object x ? Flow.Ok(x).Then(y => S.Take(Kind(y))) : S.Take(1)",
        "Kind((object)Value)")]
    // The same for a parameter of a lambda, and for a value that comes from it.
    [InlineData(
        "S.Give<dynamic>(4).Then<object, int>((object x) => S.Take((int)Kind(x)))",
        "Kind((object)Value)")]
    [InlineData("S.Give<dynamic>(4).Then<object, int>(x => S.Take((int)Kind(x)))", "Kind((object)Value)")]
    [InlineData(
        "S.Give<dynamic>(4).Then<object, int>((object x) => Flow.Ok(x).Then(y => S.Take((int)Kind(y))))",
        "Kind((object)Value)")]
    [InlineData(
        "S.Give<dynamic>(4).Then<object, int>((object x) => from y in Flow.Ok(x) from z in S.Take((int)Kind(y)) select z)",
        "Kind((object)Value)")]
    [InlineData(
        "S.Give<dynamic>(4).Then<object, int>(x => S.Take(1).Map(_ => x).Map(y => y).Then(z => S.Take((int)Kind(z))))",
        "Kind((object)Value)")]
    [InlineData(
        "S.Give<dynamic>(4).Then<object, object>(x => from q in S.Take(1) select x).Then(y => S.Take((int)Kind(y)))",
        "Kind((object)Value)")]
    [InlineData(
        "S.Give<dynamic>(4).Then<object, object>(x => Number > 3 ? Flow.Ok(x) : Flow.Ok(x)).Then(y => S.Take((int)Kind(y)))",
        "Kind((object)Value)")]
    [InlineData(
        "Flow.WhenAll(S.Give(4), S.Give(5)).Then<int, int, int>((a, b) => Read(a) is object x ? S.Take(Kind(x)) : S.Take(b))",
        "Kind((object)Value)")]
    // A parameter that is dynamic by its inferred or its constructed type.
    [InlineData("S.Box(4).Then<dynamic, int>(x => S.Take((int)Kind(x)))", "(int)Kind(Value)")]
    [InlineData("S.Box(4).Map<dynamic, int>(x => (int)Kind(x))", "(int)Kind(Value)")]
    [InlineData("Flow.Using<dynamic, int>(S.Box(4), x => S.Take((int)Kind(x)))", "(int)Kind(Value)")]
    [InlineData(
        "Flow.Using<dynamic, int>(S.Box(4), x => S.Take(1).Map(_ => x).Map(y => y).Then(z => S.Take((int)Kind(z))))",
        "(int)Kind(Value)")]
    [InlineData(
        "S.Give(new List<object> { Value }).Then<List<object>, int>((List<dynamic> l) => S.Take((int)Kind(l[0])))",
        "(int)Kind(Value)")]
    [InlineData(
        "S.Box(4).Then<dynamic, int>(x => S.Take(1).Map(_ => x).Then(y => S.Take((int)Kind(y))))",
        "(int)Kind(Value)")]
    [InlineData(
        "S.Box(4).Then<dynamic, int>(x => from q in S.Take(1) let y = x from z in S.Take((int)Kind(y)) select z)",
        "(int)Kind(Value)")]
    [InlineData(
        "S.Box(4).Then<dynamic, dynamic>(x => from q in S.Take(1) select x).Then(y => S.Take((int)Kind(y)))",
        "(int)Kind(Value)")]
    [InlineData(
        "S.Box(4).Then<dynamic, dynamic>(x => from q in S.Take(1) let y = x select y).Then(y => S.Take((int)Kind(y)))",
        "(int)Kind(Value)")]
    [InlineData(
        "S.Box(4).Then<dynamic, int>(x => S.Take(1).Map(_ => x).Then<object, int>(y => Flow.Ok(y).Then(z => S.Take((int)Kind(z)))))",
        "Kind((object)Value)")]
    [InlineData(
        "S.Give<(dynamic, int)>((Read(4), 1)).Then<object, int, int>((a, b) => S.Take(1).Map(_ => a).Then(c => S.Take((int)Kind(c) + b)))",
        "Kind((object)Value) + 1")]
    [InlineData(
        "S.Give(new List<dynamic> { Value }).Then<List<object>, int>(l => S.Take(1).Map(_ => l).Then(k => S.Take((int)Kind(k[0]))))",
        "Kind((object)Value)")]
    // A type that the code writes needs no inference.
    [InlineData("S.Box(4).Map<dynamic, object>(x => x).Then(y => S.Take((int)Kind(y)))", "Kind((object)Value)")]
    [InlineData(
        "Read(4) is object x ? S.Give(new List<object> { x }).Then(l => S.Take((int)Kind(l[0]))) : S.Take(1)",
        "Kind((object)Value)")]
    [InlineData(
        "Read(4) is object x ? S.Give(new List<dynamic> { x }).Then(l => S.Take((int)Kind(l[0]))) : S.Take(1)",
        "(int)Kind(Value)")]
    [InlineData(
        "Read(4) is object x ? S.Give(new[] { (int)Kind(x) }).Then(l => S.Take(l[0])) : S.Take(1)",
        "Kind((object)Value)")]
    [InlineData(
        "Read(4) is int x ? S.Give(new[] { Value, x }).Then(l => S.Take((int)Kind(l[1]))) : S.Take(1)",
        "(int)Kind(Value)")]
    [InlineData(
        "Read(4) is var x ? S.Give(new[] { x }).Then(l => S.Take((int)Kind(l[0]))) : S.Take(1)",
        "(int)Kind(Value)")]
    // The copies of a condition, an argument and a choice that read the value.
    [InlineData("S.Give(new Indexed()).Then(r => r[0] != null ? S.Take(r.Name!.Length) : S.Take(1))", "4")]
    [InlineData("S.ReadRow(4).Then(r => r.Self.Any != null ? S.Take(r.Name!.Length) : S.Take(1))", "4")]
    [InlineData(
        "S.Take(4).Then(i => Text != null && i.Peek() != null ? S.Take(Text!.Length) : S.Take(1))",
        "4")]
    [InlineData(
        "S.Take(4).Then(i => Text != null && Open(i) != null ? S.Take(Text!.Length) : S.Take(1))",
        "4")]
    [InlineData(
        "S.Give(new Summed()).Then(r => (r + 1) != null ? S.Take(r.Name!.Length) : S.Take(1))",
        "4")]
    [InlineData(
        "from x in S.Give<dynamic?>(4) from z in (x is var w ? w is var v ? S.Take((int)Kind(v)) : S.Take(1) : S.Take(2)) select z",
        "(int)Kind(Value)")]
    [InlineData("Flow.Using(S.ReadRow(4), r => r.Any != null ? S.Take(r.Name!.Length) : S.Take(1))", "4")]
    [InlineData(
        "S.ReadRow(4).Then(r => Text != null && r.Any > 3 ? S.Take((int)Kind(r.Any)) : S.Take(r.Name!.Length))",
        "(int)Kind(Value)")]
    [InlineData(
        "S.ReadRow(4).Then(r => r.Any is int i && r.Any >= i ? S.Take((int)Kind(r.Any)) : S.Take(r.Name!.Length))",
        "(int)Kind(Value)")]
    [InlineData(
        "S.Box(4).Then<object, int>((dynamic x) => S.Tag(S.Take(1), new string('a', (int)Kind(x) - 2000)))",
        "1")]
    [InlineData(
        "S.Box(4).Then<object, int>((dynamic x) => (int)Kind(x) is var k ? S.Take(k) : S.Take(1))",
        "(int)Kind(Value)")]
    [InlineData(
        "Read(4) is var x ? S.Fail().OrElse(e => e switch { S.Fail.Denied when Value > 9 => S.Take(1), _ => S.Take((int)Kind(x)) }) : S.Take(1)",
        "(int)Kind(Value)")]
    [InlineData(
        "S.Give(new Indexed[] { new() }).Then(l => l[0][0] != null ? S.Take(l[0].Name!.Length) : S.Take(1))",
        "4")]
    [InlineData(
        "S.ReadRow(4).Then(r => S.Give(new List<Row> { r })).Then(l => l.Select(r => r).First().Any != null ? S.Take(l[0].Name!.Length) : S.Take(1))",
        "4")]
    [InlineData(
        "S.Give(new Opener(() => 4)).Then(f => Text != null && f() != null ? S.Take(Text!.Length) : S.Take(1))",
        "Text!.Length")]
    [InlineData(
        "S.ReadRow(4).Then(r => Text != null && r.TryOpen(out var a) && a != null ? S.Take(Text!.Length) : S.Take(1))",
        "Text!.Length")]
    [InlineData(
        "S.ReadRow(4).Then(r => Text != null && r is (var a, _) && a != null ? S.Take(Text!.Length) : S.Take(1))",
        "Text!.Length")]
    [InlineData(
        "S.Give(new KeyValuePair<int, object>(1, new Indexed())).Then(p => Text != null && ((Indexed)p.Value)[0] != null ? S.Take(Text!.Length) : S.Take(1))",
        "Text!.Length")]
    [InlineData(
        "new Indexed() is var q ? S.Take(0).Then(i => Text != null && q[i] != null ? S.Take(Text!.Length) : S.Take(1)) : S.Take(2)",
        "Text!.Length")]
    [InlineData(
        "S.Give(new Indexed()).Then((Indexed q) => S.Take(0).Then(i => Text != null && q[i] != null ? S.Take(Text!.Length) : S.Take(1)))",
        "Text!.Length")]
    [InlineData(
        "S.Give((A: new List<int> { 1 }, B: new List<Row> { new(4) })).Then(p => Text != null && p.A[0] > 0 && p.B[0].Any != null ? S.Take(Text!.Length) : S.Take(1))",
        "Text!.Length")]
    // Members that nest the type of their receiver, without a dynamic value and before one.
    [InlineData(
        "S.Give(Numbers).Then(n => n.Chunk(1).Index().Select(c => c).Count() > 1 ? S.Take(2) : S.Take(1))",
        "2")]
    [InlineData(
        "S.Give(new List<int> { 1 }).Then(l => l.ConvertAll(c => c).Count > 0 ? S.Take(2) : S.Take(1))",
        "2")]
    [InlineData(
        "S.Give(Items).Then(l => l.Chunk(1).Select(c => c).First()[0] > 1 ? S.Take(2) : S.Take(1))",
        "2")]
    // A loop over dynamic values with typed items.
    [InlineData(
        "Read(4) switch { null => S.Take(0), var t => Flow.ForEach(Numbers, i => S.Take(i + (int)t)).Map(all => all[0]) }",
        "Numbers[0] + (int)Value")]
    public async Task Generate_Should_RunLikePlainCSharp_When_AValueIsDynamic(string body, string plain)
    {
        // arrange
        var run = CreateTest(body, plain).Run();

        // act
        var values = await RunAsync(run);

        // assert
        Assert.Equal(values.Plain, values.Compiled);
        Assert.Equal(values.Plain, values.Walked);
    }

    // C# does not let a class or a struct implement an interface with dynamic in its type arguments.
    [Theory]
    // The resource, the body and the release of Using.
    [InlineData(
        "Flow.Using(S.GiveLater<dynamic>(4), x => S.Take((int)Kind(x)), x => S.Close((int)x))",
        "(int)Kind(Value)")]
    [InlineData(
        "Flow.Using<dynamic, dynamic>(S.Give<dynamic>(4), x => S.GiveLater<dynamic>((object)(x + 1)), x => S.CloseLater((int)x)).Then(y => S.Take((int)Kind(y)))",
        "(int)Kind(Value + 1)")]
    [InlineData(
        "Flow.Using(S.GiveLater(Items), x => S.GiveLater<dynamic>((object)x[0]), x => S.CloseLater((int)x[0])).Map(y => (int)Kind(y))",
        "(int)Kind(Items[0])")]
    [InlineData(
        "Flow.Using<dynamic, int>(S.Give<object>(4), x => S.GiveLater<int>((int)Kind(x)), x => S.CloseLater((int)x))",
        "(int)Kind(Value)")]
    [InlineData(
        "Flow.Using<object, int>(S.Give<dynamic>(4), x => S.GiveLater<int>(Kind(x)), x => S.CloseLater((int)x))",
        "Kind((object)Value)")]
    [InlineData(
        "Flow.Using<dynamic?, int>(S.Give<dynamic?>(null), x => S.GiveLater<int>(x == null ? 1 : 2), x => S.CloseLater(3))",
        "1")]
    [InlineData(
        "Flow.Ok(new System.IO.MemoryStream()).Then(m => Flow.Using(S.GiveLater<dynamic>(m), x => S.Take(1)).Map(x => m.CanRead ? x : 2))",
        "2")]
    [InlineData(
        "Flow.Using(Flow.WhenAll(S.Give<dynamic>(4), S.Take(5)), x => S.GiveLater<int>(x.Item2), x => S.Close((int)x.Item1)).Map(y => y + 1)",
        "6")]
    // The branches of WhenAll.
    [InlineData(
        "Flow.WhenAll(S.Give<dynamic>(4), S.Take(5)).Then((a, b) => S.Take((int)Kind(a) + b))",
        "(int)Kind(Value) + 5")]
    [InlineData(
        "Flow.WhenAll(S.Take(5), S.GiveLater<dynamic>(4)).Map((a, b) => (int)Kind(b) + a)",
        "(int)Kind(Value) + 5")]
    [InlineData(
        "Flow.WhenAll(S.Give<dynamic>(4), S.GiveLater(Items), S.Give(Pair)).Then((a, b, c) => S.Take((int)Kind(a) + (int)Kind(b[0]) + (int)Kind(c.A) + c.B))",
        "(int)Kind(Value) + (int)Kind(Items[0]) + (int)Kind(Pair.A) + Pair.B")]
    [InlineData(
        "from p in Flow.WhenAll(S.Give<dynamic>(4), S.Give<dynamic?>(5)) from y in S.Take((int)Kind(p.Item1) + (int)Kind(p.Item2)) select y",
        "(int)Kind(Value) + (int)Kind(Value + 1)")]
    [InlineData(
        "Flow.WhenAll(Flow.WhenAll(S.Give<dynamic>(4), S.Take(5)), S.Take(6)).Map((a, b) => (int)Kind(a.Item1) + b)",
        "(int)Kind(Value) + 6")]
    [InlineData(
        "Flow.WhenAll(S.Give(new Dictionary<string, dynamic[]> { [\"a\"] = [4] }), S.Take(5)).Map((a, b) => (int)Kind(a[\"a\"][0]) + b)",
        "(int)Kind(Value) + 5")]
    [InlineData(
        "S.Give<dynamic>(4).Then(x => Flow.WhenAll(S.Take((int)Kind(x)), S.GiveLater<dynamic>((object)x))).Map((a, b) => a + (int)b)",
        "(int)Kind(Value) + 4")]
    // The child of a wrapper.
    [InlineData(
        "S.Same(Flow.Ok(new List<dynamic> { Value })).Then(x => S.Take((int)Kind(x[0])))",
        "(int)Kind(Value)")]
    [InlineData(
        "S.Same(S.GiveLater<dynamic>(4).Then(x => S.Give<dynamic>((object)(x + 1)))).Then(x => S.Take((int)Kind(x)))",
        "(int)Kind(Value + 1)")]
    [InlineData("S.Same(Flow.Ok(Pair)).Then(x => S.Take((int)Kind(x.A) + x.B))", "(int)Kind(Pair.A) + Pair.B")]
    [InlineData(
        "S.Same(S.Same(S.Give<dynamic>(4).Do(S.Close(1)))).Then(x => S.Take((int)Kind(x)))",
        "(int)Kind(Value)")]
    [InlineData("S.Open(S.Give<dynamic>(4).Do(S.Close(1)))", "(int)Kind(Value)")]
    [InlineData(
        "S.Same(Flow.WhenAll(S.Give<dynamic>(4), S.Take(5))).Then(x => S.Take((int)Kind(x.Item1)))",
        "(int)Kind(Value)")]
    // The results of a concurrent loop.
    [InlineData(
        "Flow.ParallelForEach(Numbers, i => S.GiveLater<dynamic>(i)).Map(all => (int)Kind(all[1]))",
        "(int)Kind(Value - 2)")]
    public async Task Generate_Should_RunLikePlainCSharp_When_AGeneratedTypeNamesADynamicValue(
        string body,
        string plain)
    {
        // arrange
        var run = CreateTest(body, plain).Run();

        // act
        var values = await RunAsync(run);

        // assert
        Assert.Equal(values.Plain, values.Compiled);
        Assert.Equal(values.Plain, values.Walked);
    }

    [Theory]
    [InlineData(
        "Library.S.Same<dynamic>(Library.S.GiveLater<dynamic>(4).Do(S.Close(1))).Then(x => S.Take((int)Kind(x)))",
        "(int)Kind(Value)")]
    [InlineData(
        "Library.S.Same(Flow.Ok(new List<dynamic> { Value })).Then(x => S.Take((int)Kind(x[0])))",
        "(int)Kind(Value)")]
    [InlineData(
        "Library.S.Same(S.GiveLater<dynamic>(4)).Then(x => S.Take((int)Kind(x)))",
        "(int)Kind(Value)")]
    [InlineData("Library.S.Open(S.Give<dynamic>(4).Do(S.Close(1)))", "(int)Value + 1")]
    [InlineData(
        "Flow.WhenAll(Library.S.GiveLater<dynamic>(4), S.Take(5)).Map((a, b) => (int)Kind(a) + b)",
        "(int)Kind(Value) + 5")]
    [InlineData(
        "Flow.Using(Library.S.GiveLater<dynamic>(4), x => S.Take((int)Kind(x)), x => S.Close((int)x))",
        "(int)Kind(Value)")]
    public async Task Generate_Should_RunLikePlainCSharp_When_AReferencedStepGivesADynamicValue(
        string body,
        string plain)
    {
        // arrange
        var library = CreateLibrary().Run();
        var test = CreateTest(body, plain, imports: "using Library;");
        test.AddReference(library.EmitReference());

        // act
        var values = await RunAsync(test.Run(), library);

        // assert
        Assert.Equal(values.Plain, values.Compiled);
        Assert.Equal(values.Plain, values.Walked);
    }

    [Fact]
    public void Generate_Should_ReportTheExpression_When_ADynamicTypeCannotBeRead()
    {
        // arrange
        var test = CreateTest(
            "Flow.ParallelForEach(new List<dynamic> { 4 }, (dynamic i) => S.GiveLater<int>((int)i)).Map(all => all[0])",
            "0");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", diagnostic.Id);
        var text = run.Input.SyntaxTrees.First().GetText(TestContext.Current.CancellationToken);
        Assert.Equal("new List<dynamic> { 4 }", text.ToString(diagnostic.Location.SourceSpan));
    }

    [Theory]
    [InlineData("Flow.ForEach(Items, i => S.Take((int)i)).Map(all => all.Length)", "FOAM201")]
    [InlineData("from x in S.Take(4) let d = (dynamic)x from y in S.Take((int)d) select y", "FOAM222")]
    [InlineData("S.Take(4).Map(x => (dynamic)x).Then(d => S.Take((int)d))", "FOAM222")]
    // Roslyn infers an array of dynamic for the step, where C# infers an array of object.
    [InlineData(
        "Read(4) is object x ? S.Give(new[] { x }).Then(y => S.Take((int)Kind(y[0]))) : S.Take(1)",
        "FOAM222")]
    public void Generate_Should_RejectTheComposition_When_AnInferredValueIsDynamic(string body, string id)
    {
        // arrange
        var test = CreateTest(body, "0");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Equal(id, Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Fact]
    public void Generate_Should_RejectTheComposition_When_AnImportedStepInfersDynamic()
    {
        // arrange
        var library = new CompilationTest(
            """
            using Foam;
            namespace Library;
            public static partial class S
            {
                [Step] public partial record Give<T>(T Value) { private T Execute() => Value; }
            }
            """,
            "Library");
        var test = CreateTest(
            "Read(4) is object x ? Library.S.Give(new[] { x }).Then(y => S.Take((int)Kind(y[0]))) : S.Take(1)",
            "0",
            imports: "using Library;");
        test.AddReference(library.Run().EmitReference());

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Equal("FOAM222", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Theory]
    [InlineData("S.Check((object)d).Then(_ => S.Use((object)d))", false)]
    [InlineData(
        "S.Check((object)d).Then(_ => d > 3 ? S.Use((object)d).Map(r => r) : S.Take(1).Map(r => r))",
        false)]
    [InlineData("S.Use((object)d)", true)]
    [InlineData("S.Check((object)Value).Then(_ => S.Use((object)d))", true)]
    // This cast can run a conversion that the type of the value declares.
    [InlineData("S.Check((object)d).Then(_ => S.Use((string)d))", true)]
    public void Generate_Should_CheckTheCondition_When_AStepResultIsDynamic(string body, bool isMissing)
    {
        // arrange
        var test = CreateTest($"S.Give<dynamic>(4).Then(d => {body})", "0");

        // act
        var run = test.Run();

        // assert
        if (isMissing)
        {
            Assert.Equal("FOAM401", Assert.Single(run.GeneratorDiagnostics).Id);
        }
        else
        {
            run.AssertValid();
        }
    }

    [Theory]
    [InlineData("Read(4) switch { var x => S.Take((object?)x == null ? 1 : 2) }")]
    [InlineData(
        "Pair switch { (var x, 3) when Number > 3 => S.Take((object?)x == null ? 1 : 2), _ => S.Take(1) }")]
    [InlineData(
        "Number switch { 7 when Try(out var x) => S.Take((object?)x == null ? 1 : 2), _ => S.Take(1) }")]
    [InlineData(
        "Items switch { List<object?> and [var x, ..] when Number > 3 => S.Take(x == null ? 1 : 2), _ => S.Take(1) }")]
    [InlineData("Read(4) switch { object and var x when Number > 3 => S.Hold(Same(x)), _ => S.Take(1) }")]
    [InlineData("from x in S.Give<dynamic?>(4) from y in S.Take((int)x.Length) select y")]
    public void Generate_Should_NotWarn_When_ASwitchArmReadsADynamicValueThatMayBeNull(string body)
    {
        // arrange
        var test = CreateTest(body, "0", "dynamic?");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_ReportTheComposition_When_ACommentWithoutAnEndHidesAParameter()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            public static partial class S
            {
                [Step] public partial record Take(int Value) { private int Execute() => Value; }
            }
            [Step] public partial record Composition
            {
                private IStep<int> Execute()
                {
                    return Flow.Validate(S.Take(1), S.Take(2)).Then((
            /* open a, b) => S.Take(a));
                }
            }
            """);

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.NotEmpty(run.GeneratorDiagnostics);
    }

    [Theory]
    [InlineData("", "Report<@dynamic>")]
    [InlineData("public sealed class @dynamic;", "Report")]
    public void Generate_Should_Compile_When_AnotherTypeIsNamedDynamic(string declaration, string record)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            {{declaration}}
            public static partial class S
            {
                [Step] public partial record Give<T>(T Value) { private T Execute() => Value; }
            }
            [Step] public partial record {{record}}(IStep<@dynamic> Child)
            {
                private IStep<@dynamic> Execute() => Child.Then(x => S.Give(x));
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("Report<@dynamic>")]
    [InlineData("Report")]
    public void Generate_Should_KeepTheName_When_AGeneratedTypeNamesAnotherTypeNamedDynamic(string record)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            {{(record == "Report" ? "public sealed class @dynamic;" : "")}}
            public static partial class S
            {
                [Step] public partial record Give<T>(T Value) { private T Execute() => Value; }
                [Step] public partial record Same<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
            }
            [Step] public partial record {{record}}(IStep<@dynamic> Child)
            {
                private IStep<@dynamic> Execute()
                    => S.Same(Child.Then(x => S.Give(x)))
                        .Then(x => Flow.WhenAll(S.Give<@dynamic>(x), S.Give(1)).Map((a, b) => a));
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.DoesNotContain(
            run.Result.GeneratedSources,
            static source => source.SourceText.ToString().Contains("IStep<object>", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(
        "Flow.Using<dynamic, int>(S.Give<dynamic>(4), y => S.GiveLater<int>((int)y), y => S.CloseLater((int)y))")]
    [InlineData("Flow.WhenAll(S.Take((int)x), S.Give<dynamic>((object)x)).Map((a, b) => a)")]
    public void Generate_Should_NotBindAGeneratedMethodAtRunTime_When_ItTakesADynamicValue(string body)
    {
        // arrange
        var test = CreateTest($"S.Give<dynamic>(4).Then(x => {body})", "0");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var kinds = run
            .Output.SyntaxTrees.Where(static tree => tree.FilePath.Contains("PlanNodes", StringComparison.Ordinal))
            .SelectMany(tree =>
            {
                var model = run.Output.GetSemanticModel(tree);
                return tree.GetRoot(TestContext.Current.CancellationToken)
                    .DescendantNodes()
                    .OfType<ExpressionSyntax>()
                    .Where(static call =>
                        call switch
                        {
                            InvocationExpressionSyntax { Expression: var method } => method.ToString(),
                            ObjectCreationExpressionSyntax { Type: var type } => type.ToString(),
                            _ => ""
                        } is var name && name.StartsWith("__FoamSite_", StringComparison.Ordinal))
                    .Select(call => model.GetOperation(call, TestContext.Current.CancellationToken)!.Kind);
            })
            .ToArray();
        Assert.Contains(OperationKind.ObjectCreation, kinds);
        Assert.DoesNotContain(OperationKind.DynamicInvocation, kinds);
        Assert.DoesNotContain(OperationKind.DynamicObjectCreation, kinds);
    }

    [Theory]
    [InlineData("S.Label((int)Read(4), S.Take(1))")]
    [InlineData("S.Tag<int>(Flow.Ok<int>(1), new string('a', (int)Kind(x) - 2000))")]
    [InlineData("S.Fail().OrElse(e => e switch { S.Fail.Denied when (int)Kind(x) > 9 => S.Take(1), _ => S.Take(2) })")]
    public void Generate_Should_NotBindAHelperAtRunTime_When_ItTakesADynamicValue(string body)
    {
        // arrange
        var test = CreateTest($"Read(4) is var x ? {body} : S.Take(1)", "0");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var calls = run
            .Output.SyntaxTrees.Where(static tree => tree.FilePath.Contains("PlanNodes", StringComparison.Ordinal))
            .SelectMany(tree =>
            {
                var model = run.Output.GetSemanticModel(tree);
                return tree.GetRoot(TestContext.Current.CancellationToken)
                    .DescendantNodes()
                    .OfType<InvocationExpressionSyntax>()
                    .Where(call => call.Expression.ToString().StartsWith("self.", StringComparison.Ordinal))
                    .Select(call => model.GetOperation(call, TestContext.Current.CancellationToken)!.Kind);
            })
            .ToArray();
        Assert.Contains(OperationKind.Invocation, calls);
        Assert.DoesNotContain(OperationKind.DynamicInvocation, calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Generate_Should_RequireProof_When_ANewTopLevelStepTakesADynamicValue(bool proven)
    {
        // arrange
        var call = proven ? "S.Check((object)d).Then(_ => new ReadChecked(d))" : "new ReadChecked(d)";
        var test = CreateTest($"S.Give<dynamic>(4).Then(d => {call})", "4");
        test.Add(
            """
            using Foam;
            [Step] public partial record ReadChecked([Requires<Checked>] object Value)
            {
                private int Execute() => (int)Value;
            }
            """,
            "ReadChecked.cs");

        // act
        var run = test.Run();
        var values = proven ? await RunAsync(run) : default;

        // assert
        if (proven)
        {
            Assert.Equal((4, 4, 4), values);
        }
        else
        {
            var issue = Assert.Single(run.GeneratorDiagnostics);
            Assert.Equal(("FOAM401", "ReadChecked"), (issue.Id, issue.Properties["foam.step"]));
        }
    }

    [Fact]
    public void Compile_Should_RejectDynamicDispatch_When_AGroupedFactoryTakesADynamicValue()
    {
        // arrange
        const string call = "S.Label(Read(4), S.Take(1))";
        var test = CreateTest($"Read(4) is var x ? {call} : S.Take(1)", "0");
        var cancellationToken = TestContext.Current.CancellationToken;

        // act
        var run = test.Run();
        var diagnostics = run.Output.GetDiagnostics(cancellationToken);

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var issue = Assert.Single(diagnostics, issue =>
            issue.Severity == DiagnosticSeverity.Error && run.Input.ContainsSyntaxTree(issue.Location.SourceTree));
        Assert.Equal("CS1973", issue.Id);
        Assert.Equal(call, issue.Location.SourceTree!.GetText(cancellationToken).ToString(issue.Location.SourceSpan));
    }

    [Fact]
    public async Task Analyze_Should_RejectDynamicDispatch_When_AnImportedGroupedFactoryIsCalledBare()
    {
        // arrange
        const string call = "Label(Read(4), S.Take(1))";
        var test = CreateTest($"Read(4) is var x ? {call} : S.Take(1)", "0", imports: "using static SExtensions;");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(diagnostics);
        Assert.Equal("FOAM206", issue.Id);
        Assert.Equal("Label", issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(issue.Location.SourceSpan));
    }

    private static CompilationTest CreateTest(string body, string plain, string readType = "dynamic", string imports = "")
    {
        var test = new CompilationTest(
            $$"""
            using System.Collections.Generic;
            using System.Linq;
            using System.Threading.Tasks;
            using Foam;
            {{imports}}
            public static partial class S
            {
                [Step] public partial record Take(int Value) { private int Execute() => Value; }
                [Step] public partial record Box(object Value) { private object Execute() => Value; }
                [Step] public partial record Hold(object Value) { private int Execute() => 1; }
                [Step] public partial record Give<T>(T Value) { private T Execute() => Value; }
                [Step] public partial record GiveLater<T>(T Value)
                {
                    private async ValueTask<T> Execute() { await Task.Yield(); return Value; }
                }
                [Step] public partial record Close(int Value) { private void Execute() { } }
                [Step] public partial record CloseLater(int Value)
                {
                    private async ValueTask Execute() => await Task.Yield();
                }
                [Step] public partial record Same<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
                [Step] public partial record Open(IStep<dynamic> Child)
                {
                    private IStep<int> Execute() => Child.Then(x => S.Take(2000 + (int)x));
                }
            }
            public sealed record Checked;
            public static partial class S
            {
                [Step] public sealed partial record Check([Ensures<Checked>] object Item) { private static bool IsChecked([Proves<Checked>] object item) => true; private IStep<Unit> Execute() => IsChecked(Item) ? Flow.Ok() : Flow.Error("unchecked"); }
                [Step] public partial record Use([Requires<Checked>] object Item) { private int Execute() => 1; }
            }
            public delegate dynamic Opener();
            public abstract record IndexedBase { public dynamic this[int index] => 4; }
            public sealed record Indexed(string? Name = "name") : IndexedBase;
            public sealed record Summed(string? Name = "name") { public static dynamic operator +(Summed left, int right) => right; }
            public sealed record Row(dynamic Any, string? Name = "name")
            {
                public Row Self => this;
                public bool TryOpen(out dynamic value) => (value = Any) != null;
            }
            public static class NumberExtensions { public static dynamic Peek(this int value) => value; }
            public static partial class S
            {
                [Step] public partial record Label<T>(object Text, IStep<T> Child) { private IStep<T> Execute() => Child; }
                [Step] public partial record Tag<T>(IStep<T> Child, string Text) { private IStep<T> Execute() => Child; }
                [Step] public partial record ReadRow(int Value) { private Row Execute() => new(Value); }
                [Step] public partial record Fail
                {
                    public sealed record Denied;
                    private Result<int> Execute() => Flow.Error(new Denied());
                }
            }
            [Step] public partial record Composition(dynamic Value, string? Text)
            {
                private IStep<int> Execute() => {{body}};
                public int Plain() => {{plain}};
                private static {{readType}} Read(int value) => value;
                private static int Kind(object? value) => 1000;
                private static int Kind(int value) => 2000 + value;
                private static int Number => 7;
                private static dynamic Open(int value) => value;
                private static T Same<T>(T value) => value;
                private static bool Try(out {{readType}} value) => (value = 4) != null;
                private static (dynamic A, int B) Pair => (2, 3);
                private static List<{{readType}}> Items => [2, 3];
                private static int[] Numbers => [1, 2];
            }
            """);
        AddDynamicReferences(test);
        return test;
    }

    private static CompilationTest CreateLibrary()
    {
        var library = new CompilationTest(
            """
            using System.Threading.Tasks;
            using Foam;
            namespace Library;
            public static partial class S
            {
                [Step] public partial record Take(int Value) { private int Execute() => Value; }
                [Step] public partial record GiveLater<T>(T Value)
                {
                    private async ValueTask<T> Execute() { await Task.Yield(); return Value; }
                }
                [Step] public partial record Same<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
                [Step] public partial record Open(IStep<dynamic> Child)
                {
                    private IStep<int> Execute() => Child.Then(x => S.Take((int)(x + 1)));
                }
            }
            """,
            "Library");
        AddDynamicReferences(library);
        return library;
    }

    private static void AddDynamicReferences(CompilationTest test)
    {
        foreach (
            var type in new[]
            {
                typeof(System.Runtime.CompilerServices.DynamicAttribute),
                typeof(Microsoft.CSharp.RuntimeBinder.Binder)
            })
        {
            test.AddReference(MetadataReference.CreateFromFile(type.Assembly.Location));
        }
    }

    private static async Task<(int Plain, int Compiled, int Walked)> RunAsync(RunResult run, RunResult? library = null)
    {
        run.AssertValid();
        using var image = new MemoryStream();
        var emission = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emission.Success, string.Join(Environment.NewLine, emission.Diagnostics));
        image.Position = 0;
        var context = new AssemblyLoadContext(nameof(DynamicValueTests), isCollectible: true);
        try
        {
            if (library is not null)
            {
                using var libraryImage = new MemoryStream();
                Assert.True(
                    library.Output.Emit(libraryImage, cancellationToken: TestContext.Current.CancellationToken).Success);
                libraryImage.Position = 0;
                context.LoadFromStream(libraryImage);
            }

            var type = context.LoadFromStream(image).GetType("Composition", throwOnError: true)!;
            var step = Activator.CreateInstance(type, 4, "text")!;
            var plain = (int)type.GetMethod("Plain")!.Invoke(step, null)!;
            var runPlans = typeof(DynamicValueTests)
                .GetMethod(nameof(RunPlans), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(type);
            var (compiled, walked) = await (Task<(int, int)>)runPlans.Invoke(null, [step])!;
            return (plain, compiled, walked);
        }
        finally
        {
            context.Unload();
        }
    }

    private static async Task<(int Compiled, int Walked)> RunPlans<TStep>(TStep step) where TStep : IStep<int>
    {
        var plan = (Plan<TStep, int>)typeof(TStep).GetProperty("Plan")!.GetValue(null)!;
        var walked = plan.RewriteWithoutCompiledMethods();
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.False(walked.Root.HasCompiledMethod);
        return (
            (await StepRuntime.Default.RunAsync(plan, step, default)).Value,
            (await StepRuntime.Default.RunAsync(walked, step, default)).Value);
    }
}
