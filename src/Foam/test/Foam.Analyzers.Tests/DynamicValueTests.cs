using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class DynamicValueTests
{
    [Theory]
    // A pattern variable, also one that names a part of the value.
    [InlineData("Read(4) is var t ? Steps.Take((int)t) : Steps.Take(1)", "Read(4) is var t ? (int)t : 1")]
    [InlineData("Read(4) is { } t ? Steps.Take((int)t + 1) : Steps.Take(1)", "Read(4) is { } t ? (int)t + 1 : 1")]
    [InlineData(
        "Read(4) is var t && t is var u ? Steps.Take((int)u) : Steps.Take(1)",
        "Read(4) is var t && t is var u ? (int)u : 1")]
    [InlineData("Pair is (var a, var b) ? Steps.Take((int)a + b) : Steps.Take(1)", "(int)Pair.A + Pair.B")]
    [InlineData("Pair is { A: var a } ? Steps.Take((int)a) : Steps.Take(1)", "(int)Pair.A")]
    [InlineData("Items is [var first, ..] ? Steps.Take((int)first) : Steps.Take(1)", "(int)Items[0]")]
    [InlineData(
        "Pair switch { (var a, var b) when a > 9 => Steps.Take(b), (var a, _) => Steps.Take((int)a) }",
        "Pair switch { (var a, var b) when a > 9 => b, (var a, _) => (int)a }")]
    // A condition, also one that reads a value from a generated factory.
    [InlineData("Read(4) > 3 ? Steps.Take(2) : Steps.Take(1)", "Read(4) > 3 ? 2 : 1")]
    [InlineData("!(Value > 3) ? Steps.Take(2) : Steps.Take((int)Value)", "!(Value > 3) ? 2 : (int)Value")]
    [InlineData(
        "Text != null && Value > 3 ? Steps.Take(Text!.Length) : Steps.Take(1)",
        "Text != null && Value > 3 ? Text!.Length : 1")]
    [InlineData(
        "from r in Steps.ReadRow(4) from x in (r.Any > 3 ? Steps.Take((int)r.Any) : Steps.Take(9)) select x",
        "Value > 3 ? (int)Value : 9")]
    [InlineData(
        "Steps.Fail().OrElse(e => Value > 3 ? Steps.Take((int)Value) : Steps.Take(1))",
        "Value > 3 ? (int)Value : 1")]
    // The result of a generic step.
    [InlineData("Steps.Give<dynamic>(4).Then(x => Steps.Take((int)(x + 1)))", "(int)(Value + 1)")]
    [InlineData("Steps.Give<dynamic>(4).Then(x => x > 3 ? Steps.Take((int)x) : Steps.Take(1))", "(int)Value")]
    [InlineData(
        "from x in Steps.Give<dynamic>(4) from y in Steps.Take((int)x) select y + (int)x",
        "(int)(Value + Value)")]
    [InlineData(
        "Flow.ForEach(Numbers, i => Steps.Give<dynamic>(i).Then(x => Steps.Take((int)(x + 1)))).Map(all => all.Length)",
        "Numbers.Length")]
    // A lambda parameter.
    [InlineData("Steps.Box(4).Then<object, int>((dynamic x) => Steps.Take((int)(x + 1)))", "(int)(Value + 1)")]
    [InlineData(
        "Steps.Box(4).Then<object, int>((dynamic x) => x > 3 ? Steps.Take((int)x) : Steps.Take(1))",
        "(int)Value")]
    [InlineData(
        "Steps.Box(4).Then<object, int>((dynamic x) => x is var t ? Steps.Take((int)(t + 1)) : Steps.Take(1))",
        "(int)(Value + 1)")]
    [InlineData(
        "Steps.Box(4).Then<object, int>((dynamic x) => Text != null && x > 3 ? Steps.Take(Text!.Length) : Steps.Take(1))",
        "Text!.Length")]
    [InlineData("Steps.Box(4).Map<object, int>((dynamic x) => x)", "(int)Value")]
    // A variable that C# declares as an object, though the value is dynamic. The two select another overload.
    [InlineData(
        "Read(4) is object x ? Steps.Take((int)Kind(x)) : Steps.Take(1)",
        "Read(4) is object x ? (int)Kind(x) : 1")]
    [InlineData(
        "Read(4) is not object x ? Steps.Take(1) : Steps.Take((int)Kind(x))",
        "Read(4) is not object x ? 1 : (int)Kind(x)")]
    [InlineData(
        "Read(4) switch { null => Steps.Take(1), object x => Steps.Take((int)Kind(x)) }",
        "Read(4) switch { null => 1, object x => (int)Kind(x) }")]
    [InlineData(
        "(Read(4), 1) is (object x, _) ? Steps.Take((int)Kind(x)) : Steps.Take(1)",
        "(Read(4), 1) is (object x, _) ? (int)Kind(x) : 1")]
    [InlineData(
        "Pair is { A: object x } ? Steps.Take((int)Kind(x)) : Steps.Take(1)",
        "Pair is { A: object x } ? (int)Kind(x) : 1")]
    [InlineData(
        "Items is [object x, ..] ? Steps.Take((int)Kind(x)) : Steps.Take(1)",
        "Items is [object x, ..] ? (int)Kind(x) : 1")]
    [InlineData(
        "Read(4) is object and var x ? Steps.Take((int)Kind(x)) : Steps.Take(1)",
        "Read(4) is object and var x ? (int)Kind(x) : 1")]
    [InlineData(
        "(Read(4), 1) is var (x, _) ? Steps.Take((int)Kind(x)) : Steps.Take(1)",
        "(Read(4), 1) is var (x, _) ? (int)Kind(x) : 1")]
    [InlineData(
        "((object)Read(4), 1) is var (x, _) ? Steps.Take((int)Kind(x)) : Steps.Take(1)",
        "((object)Read(4), 1) is var (x, _) ? (int)Kind(x) : 1")]
    [InlineData(
        "((object?)Read(4), 1) is var (x, _) ? Steps.Take((int)Kind(x)) : Steps.Take(1)",
        "Kind((object)Value)")]
    [InlineData(
        "Read(4) is object x ? (x, 1) is var (y, _) ? Steps.Take((int)Kind(y)) : Steps.Take(1) : Steps.Take(2)",
        "Kind((object)Value)")]
    [InlineData(
        "Items is List<object> l ? Steps.Take((int)Kind(l[0])) : Steps.Take(1)",
        "Items is List<object> l ? (int)Kind(l[0]) : 1")]
    [InlineData(
        "Read(4) is object x ? Flow.Ok(x).Then(y => Steps.Take(Kind(y))) : Steps.Take(1)",
        "Kind((object)Value)")]
    // The same for a parameter of a lambda, and for a value that comes from it.
    [InlineData(
        "Steps.Give<dynamic>(4).Then<object, int>((object x) => Steps.Take((int)Kind(x)))",
        "Kind((object)Value)")]
    [InlineData("Steps.Give<dynamic>(4).Then<object, int>(x => Steps.Take((int)Kind(x)))", "Kind((object)Value)")]
    [InlineData(
        "Steps.Give<dynamic>(4).Then<object, int>((object x) => Flow.Ok(x).Then(y => Steps.Take((int)Kind(y))))",
        "Kind((object)Value)")]
    [InlineData(
        "Steps.Give<dynamic>(4).Then<object, int>((object x) => from y in Flow.Ok(x) from z in Steps.Take((int)Kind(y)) select z)",
        "Kind((object)Value)")]
    [InlineData(
        "Steps.Give<dynamic>(4).Then<object, int>(x => Steps.Take(1).Map(_ => x).Map(y => y).Then(z => Steps.Take((int)Kind(z))))",
        "Kind((object)Value)")]
    [InlineData(
        "Steps.Give<dynamic>(4).Then<object, object>(x => from q in Steps.Take(1) select x).Then(y => Steps.Take((int)Kind(y)))",
        "Kind((object)Value)")]
    [InlineData(
        "Steps.Give<dynamic>(4).Then<object, object>(x => Number > 3 ? Flow.Ok(x) : Flow.Ok(x)).Then(y => Steps.Take((int)Kind(y)))",
        "Kind((object)Value)")]
    [InlineData(
        "Flow.WhenAll(Steps.Give(4), Steps.Give(5)).Then<int, int, int>((a, b) => Read(a) is object x ? Steps.Take(Kind(x)) : Steps.Take(b))",
        "Kind((object)Value)")]
    // A parameter that is dynamic by its inferred or its constructed type.
    [InlineData("Steps.Box(4).Then<dynamic, int>(x => Steps.Take((int)Kind(x)))", "(int)Kind(Value)")]
    [InlineData("Steps.Box(4).Map<dynamic, int>(x => (int)Kind(x))", "(int)Kind(Value)")]
    [InlineData("Flow.Using<dynamic, int>(Steps.Box(4), x => Steps.Take((int)Kind(x)))", "(int)Kind(Value)")]
    [InlineData(
        "Flow.Using<dynamic, int>(Steps.Box(4), x => Steps.Take(1).Map(_ => x).Map(y => y).Then(z => Steps.Take((int)Kind(z))))",
        "(int)Kind(Value)")]
    [InlineData(
        "Steps.Give(new List<object> { Value }).Then<List<object>, int>((List<dynamic> l) => Steps.Take((int)Kind(l[0])))",
        "(int)Kind(Value)")]
    [InlineData(
        "Steps.Box(4).Then<dynamic, int>(x => Steps.Take(1).Map(_ => x).Then(y => Steps.Take((int)Kind(y))))",
        "(int)Kind(Value)")]
    [InlineData(
        "Steps.Box(4).Then<dynamic, int>(x => from q in Steps.Take(1) let y = x from z in Steps.Take((int)Kind(y)) select z)",
        "(int)Kind(Value)")]
    [InlineData(
        "Steps.Box(4).Then<dynamic, dynamic>(x => from q in Steps.Take(1) select x).Then(y => Steps.Take((int)Kind(y)))",
        "(int)Kind(Value)")]
    [InlineData(
        "Steps.Box(4).Then<dynamic, dynamic>(x => from q in Steps.Take(1) let y = x select y).Then(y => Steps.Take((int)Kind(y)))",
        "(int)Kind(Value)")]
    [InlineData(
        "Steps.Box(4).Then<dynamic, int>(x => Steps.Take(1).Map(_ => x).Then<object, int>(y => Flow.Ok(y).Then(z => Steps.Take((int)Kind(z)))))",
        "Kind((object)Value)")]
    [InlineData(
        "Steps.Give<(dynamic, int)>((Read(4), 1)).Then<object, int, int>((a, b) => Steps.Take(1).Map(_ => a).Then(c => Steps.Take((int)Kind(c) + b)))",
        "Kind((object)Value) + 1")]
    [InlineData(
        "Steps.Give(new List<dynamic> { Value }).Then<List<object>, int>(l => Steps.Take(1).Map(_ => l).Then(k => Steps.Take((int)Kind(k[0]))))",
        "Kind((object)Value)")]
    // A type that the code writes needs no inference.
    [InlineData("Steps.Box(4).Map<dynamic, object>(x => x).Then(y => Steps.Take((int)Kind(y)))", "Kind((object)Value)")]
    [InlineData(
        "Read(4) is object x ? Steps.Give(new List<object> { x }).Then(l => Steps.Take((int)Kind(l[0]))) : Steps.Take(1)",
        "Kind((object)Value)")]
    [InlineData(
        "Read(4) is object x ? Steps.Give(new List<dynamic> { x }).Then(l => Steps.Take((int)Kind(l[0]))) : Steps.Take(1)",
        "(int)Kind(Value)")]
    [InlineData(
        "Read(4) is object x ? Steps.Give(new[] { (int)Kind(x) }).Then(l => Steps.Take(l[0])) : Steps.Take(1)",
        "Kind((object)Value)")]
    [InlineData(
        "Read(4) is int x ? Steps.Give(new[] { Value, x }).Then(l => Steps.Take((int)Kind(l[1]))) : Steps.Take(1)",
        "(int)Kind(Value)")]
    [InlineData(
        "Read(4) is var x ? Steps.Give(new[] { x }).Then(l => Steps.Take((int)Kind(l[0]))) : Steps.Take(1)",
        "(int)Kind(Value)")]
    // The copies of a condition, an argument and a choice that read the value.
    [InlineData("Steps.Give(new Indexed()).Then(r => r[0] != null ? Steps.Take(r.Name!.Length) : Steps.Take(1))", "4")]
    [InlineData("Steps.ReadRow(4).Then(r => r.Self.Any != null ? Steps.Take(r.Name!.Length) : Steps.Take(1))", "4")]
    [InlineData(
        "Steps.Take(4).Then(i => Text != null && i.Peek() != null ? Steps.Take(Text!.Length) : Steps.Take(1))",
        "4")]
    [InlineData(
        "Steps.Take(4).Then(i => Text != null && Open(i) != null ? Steps.Take(Text!.Length) : Steps.Take(1))",
        "4")]
    [InlineData(
        "Steps.Give(new Summed()).Then(r => (r + 1) != null ? Steps.Take(r.Name!.Length) : Steps.Take(1))",
        "4")]
    [InlineData(
        "from x in Steps.Give<dynamic?>(4) from z in (x is var w ? w is var v ? Steps.Take((int)Kind(v)) : Steps.Take(1) : Steps.Take(2)) select z",
        "(int)Kind(Value)")]
    [InlineData("Flow.Using(Steps.ReadRow(4), r => r.Any != null ? Steps.Take(r.Name!.Length) : Steps.Take(1))", "4")]
    [InlineData(
        "Steps.ReadRow(4).Then(r => Text != null && r.Any > 3 ? Steps.Take((int)Kind(r.Any)) : Steps.Take(r.Name!.Length))",
        "(int)Kind(Value)")]
    [InlineData(
        "Steps.ReadRow(4).Then(r => r.Any is int i && r.Any >= i ? Steps.Take((int)Kind(r.Any)) : Steps.Take(r.Name!.Length))",
        "(int)Kind(Value)")]
    [InlineData(
        "Steps.Box(4).Then<object, int>((dynamic x) => Steps.Tag(Steps.Take(1), new string('a', (int)Kind(x) - 2000)))",
        "1")]
    [InlineData(
        "Steps.Box(4).Then<object, int>((dynamic x) => (int)Kind(x) is var k ? Steps.Take(k) : Steps.Take(1))",
        "(int)Kind(Value)")]
    [InlineData(
        "Read(4) is var x ? Steps.Fail().OrElse(e => e switch { Fail.Denied when Value > 9 => Steps.Take(1), _ => Steps.Take((int)Kind(x)) }) : Steps.Take(1)",
        "(int)Kind(Value)")]
    [InlineData(
        "Steps.Give(new Indexed[] { new() }).Then(l => l[0][0] != null ? Steps.Take(l[0].Name!.Length) : Steps.Take(1))",
        "4")]
    [InlineData(
        "Steps.ReadRow(4).Then(r => Steps.Give(new List<Row> { r })).Then(l => l.Select(r => r).First().Any != null ? Steps.Take(l[0].Name!.Length) : Steps.Take(1))",
        "4")]
    [InlineData(
        "Steps.Give(new Opener(() => 4)).Then(f => Text != null && f() != null ? Steps.Take(Text!.Length) : Steps.Take(1))",
        "Text!.Length")]
    [InlineData(
        "Steps.ReadRow(4).Then(r => Text != null && r.TryOpen(out var a) && a != null ? Steps.Take(Text!.Length) : Steps.Take(1))",
        "Text!.Length")]
    [InlineData(
        "Steps.ReadRow(4).Then(r => Text != null && r is (var a, _) && a != null ? Steps.Take(Text!.Length) : Steps.Take(1))",
        "Text!.Length")]
    [InlineData(
        "Steps.Give(new KeyValuePair<int, object>(1, new Indexed())).Then(p => Text != null && ((Indexed)p.Value)[0] != null ? Steps.Take(Text!.Length) : Steps.Take(1))",
        "Text!.Length")]
    [InlineData(
        "new Indexed() is var q ? Steps.Take(0).Then(i => Text != null && q[i] != null ? Steps.Take(Text!.Length) : Steps.Take(1)) : Steps.Take(2)",
        "Text!.Length")]
    [InlineData(
        "Steps.Give(new Indexed()).Then((Indexed q) => Steps.Take(0).Then(i => Text != null && q[i] != null ? Steps.Take(Text!.Length) : Steps.Take(1)))",
        "Text!.Length")]
    [InlineData(
        "Steps.Give((A: new List<int> { 1 }, B: new List<Row> { new(4) })).Then(p => Text != null && p.A[0] > 0 && p.B[0].Any != null ? Steps.Take(Text!.Length) : Steps.Take(1))",
        "Text!.Length")]
    // Members that nest the type of their receiver, without a dynamic value and before one.
    [InlineData(
        "Steps.Give(Numbers).Then(n => n.Chunk(1).Index().Select(c => c).Count() > 1 ? Steps.Take(2) : Steps.Take(1))",
        "2")]
    [InlineData(
        "Steps.Give(new List<int> { 1 }).Then(l => l.ConvertAll(c => c).Count > 0 ? Steps.Take(2) : Steps.Take(1))",
        "2")]
    [InlineData(
        "Steps.Give(Items).Then(l => l.Chunk(1).Select(c => c).First()[0] > 1 ? Steps.Take(2) : Steps.Take(1))",
        "2")]
    // A loop over dynamic values with typed items.
    [InlineData(
        "Read(4) switch { null => Steps.Take(0), var t => Flow.ForEach(Numbers, i => Steps.Take(i + (int)t)).Map(all => all[0]) }",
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
        "Flow.Using(Steps.GiveLater<dynamic>(4), x => Steps.Take((int)Kind(x)), x => Steps.Close((int)x))",
        "(int)Kind(Value)")]
    [InlineData(
        "Flow.Using<dynamic, dynamic>(Steps.Give<dynamic>(4), x => Steps.GiveLater<dynamic>((object)(x + 1)), x => Steps.CloseLater((int)x)).Then(y => Steps.Take((int)Kind(y)))",
        "(int)Kind(Value + 1)")]
    [InlineData(
        "Flow.Using(Steps.GiveLater(Items), x => Steps.GiveLater<dynamic>((object)x[0]), x => Steps.CloseLater((int)x[0])).Map(y => (int)Kind(y))",
        "(int)Kind(Items[0])")]
    [InlineData(
        "Flow.Using<dynamic, int>(Steps.Give<object>(4), x => Steps.GiveLater<int>((int)Kind(x)), x => Steps.CloseLater((int)x))",
        "(int)Kind(Value)")]
    [InlineData(
        "Flow.Using<object, int>(Steps.Give<dynamic>(4), x => Steps.GiveLater<int>(Kind(x)), x => Steps.CloseLater((int)x))",
        "Kind((object)Value)")]
    [InlineData(
        "Flow.Using<dynamic?, int>(Steps.Give<dynamic?>(null), x => Steps.GiveLater<int>(x == null ? 1 : 2), x => Steps.CloseLater(3))",
        "1")]
    [InlineData(
        "Flow.Ok(new System.IO.MemoryStream()).Then(m => Flow.Using(Steps.GiveLater<dynamic>(m), x => Steps.Take(1)).Map(x => m.CanRead ? x : 2))",
        "2")]
    [InlineData(
        "Flow.Using(Flow.WhenAll(Steps.Give<dynamic>(4), Steps.Take(5)), x => Steps.GiveLater<int>(x.Item2), x => Steps.Close((int)x.Item1)).Map(y => y + 1)",
        "6")]
    // The branches of WhenAll.
    [InlineData(
        "Flow.WhenAll(Steps.Give<dynamic>(4), Steps.Take(5)).Then((a, b) => Steps.Take((int)Kind(a) + b))",
        "(int)Kind(Value) + 5")]
    [InlineData(
        "Flow.WhenAll(Steps.Take(5), Steps.GiveLater<dynamic>(4)).Map((a, b) => (int)Kind(b) + a)",
        "(int)Kind(Value) + 5")]
    [InlineData(
        "Flow.WhenAll(Steps.Give<dynamic>(4), Steps.GiveLater(Items), Steps.Give(Pair)).Then((a, b, c) => Steps.Take((int)Kind(a) + (int)Kind(b[0]) + (int)Kind(c.A) + c.B))",
        "(int)Kind(Value) + (int)Kind(Items[0]) + (int)Kind(Pair.A) + Pair.B")]
    [InlineData(
        "from p in Flow.WhenAll(Steps.Give<dynamic>(4), Steps.Give<dynamic?>(5)) from y in Steps.Take((int)Kind(p.Item1) + (int)Kind(p.Item2)) select y",
        "(int)Kind(Value) + (int)Kind(Value + 1)")]
    [InlineData(
        "Flow.WhenAll(Flow.WhenAll(Steps.Give<dynamic>(4), Steps.Take(5)), Steps.Take(6)).Map((a, b) => (int)Kind(a.Item1) + b)",
        "(int)Kind(Value) + 6")]
    [InlineData(
        "Flow.WhenAll(Steps.Give(new Dictionary<string, dynamic[]> { [\"a\"] = [4] }), Steps.Take(5)).Map((a, b) => (int)Kind(a[\"a\"][0]) + b)",
        "(int)Kind(Value) + 5")]
    [InlineData(
        "Steps.Give<dynamic>(4).Then(x => Flow.WhenAll(Steps.Take((int)Kind(x)), Steps.GiveLater<dynamic>((object)x))).Map((a, b) => a + (int)b)",
        "(int)Kind(Value) + 4")]
    // The child of a wrapper.
    [InlineData(
        "Steps.Same(Flow.Ok(new List<dynamic> { Value })).Then(x => Steps.Take((int)Kind(x[0])))",
        "(int)Kind(Value)")]
    [InlineData(
        "Steps.Same(Steps.GiveLater<dynamic>(4).Then(x => Steps.Give<dynamic>((object)(x + 1)))).Then(x => Steps.Take((int)Kind(x)))",
        "(int)Kind(Value + 1)")]
    [InlineData("Steps.Same(Flow.Ok(Pair)).Then(x => Steps.Take((int)Kind(x.A) + x.B))", "(int)Kind(Pair.A) + Pair.B")]
    [InlineData(
        "Steps.Same(Steps.Same(Steps.Give<dynamic>(4).Do(Steps.Close(1)))).Then(x => Steps.Take((int)Kind(x)))",
        "(int)Kind(Value)")]
    [InlineData("Steps.Open(Steps.Give<dynamic>(4).Do(Steps.Close(1)))", "(int)Kind(Value)")]
    [InlineData(
        "Steps.Same(Flow.WhenAll(Steps.Give<dynamic>(4), Steps.Take(5))).Then(x => Steps.Take((int)Kind(x.Item1)))",
        "(int)Kind(Value)")]
    // The results of a concurrent loop.
    [InlineData(
        "Flow.ParallelForEach(Numbers, i => Steps.GiveLater<dynamic>(i)).Map(all => (int)Kind(all[1]))",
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
        "Library.Steps.Same<dynamic>(Library.Steps.GiveLater<dynamic>(4).Do(Steps.Close(1))).Then(x => Steps.Take((int)Kind(x)))",
        "(int)Kind(Value)")]
    [InlineData(
        "Library.Steps.Same(Flow.Ok(new List<dynamic> { Value })).Then(x => Steps.Take((int)Kind(x[0])))",
        "(int)Kind(Value)")]
    [InlineData("Library.Steps.Open(Steps.Give<dynamic>(4).Do(Steps.Close(1)))", "(int)Value + 1")]
    [InlineData(
        "Flow.WhenAll(Library.Steps.GiveLater<dynamic>(4), Steps.Take(5)).Map((a, b) => (int)Kind(a) + b)",
        "(int)Kind(Value) + 5")]
    [InlineData(
        "Flow.Using(Library.Steps.GiveLater<dynamic>(4), x => Steps.Take((int)Kind(x)), x => Steps.Close((int)x))",
        "(int)Kind(Value)")]
    public async Task Generate_Should_RunLikePlainCSharp_When_AReferencedStepGivesADynamicValue(
        string body,
        string plain)
    {
        // arrange
        var library = CreateLibrary().Run();
        var test = CreateTest(body, plain);
        test.AddReference(library.EmitReference());

        // act
        var values = await RunAsync(test.Run(), library);

        // assert
        Assert.Equal(values.Plain, values.Compiled);
        Assert.Equal(values.Plain, values.Walked);
    }

    [Theory]
    [InlineData(
        "Library.Steps.Same(Steps.GiveLater<dynamic>(4)).Then(x => Steps.Take((int)x))",
        "FOAM206",
        "Library.Steps.Same(Steps.GiveLater<dynamic>(4))")]
    [InlineData(
        "Flow.ParallelForEach(new List<dynamic> { 4 }, (dynamic i) => Steps.GiveLater<int>((int)i)).Map(all => all[0])",
        "FOAM201",
        "new List<dynamic> { 4 }")]
    public void Generate_Should_ReportTheExpression_When_ADynamicTypeCannotBeRead(string body, string id, string source)
    {
        // arrange
        var test = CreateTest(body, "0");
        test.AddReference(CreateLibrary().Run().EmitReference());

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal(id, diagnostic.Id);
        var text = run.Input.SyntaxTrees.First().GetText(TestContext.Current.CancellationToken);
        Assert.Equal(source, text.ToString(diagnostic.Location.SourceSpan));
    }

    [Theory]
    [InlineData("Flow.ForEach(Items, i => Steps.Take((int)i)).Map(all => all.Length)", "FOAM201")]
    [InlineData("from x in Steps.Take(4) let d = (dynamic)x from y in Steps.Take((int)d) select y", "FOAM222")]
    [InlineData("Steps.Take(4).Map(x => (dynamic)x).Then(d => Steps.Take((int)d))", "FOAM222")]
    // Roslyn infers an array of dynamic for the step, where C# infers an array of object.
    [InlineData(
        "Read(4) is object x ? Steps.Give(new[] { x }).Then(y => Steps.Take((int)Kind(y[0]))) : Steps.Take(1)",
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
            [Step] public partial record Give<T>(T Value) { private T Execute() => Value; }
            """,
            "Library");
        var test = CreateTest(
            "Read(4) is object x ? Library.Steps.Give(new[] { x }).Then(y => Steps.Take((int)Kind(y[0]))) : Steps.Take(1)",
            "0");
        test.AddReference(library.Run().EmitReference());

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Equal("FOAM222", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Theory]
    [InlineData("Steps.Check((object)d).Then(_ => Steps.Use((object)d))", false)]
    [InlineData(
        "Steps.Check((object)d).Then(_ => d > 3 ? Steps.Use((object)d).Map(r => r) : Steps.Take(1).Map(r => r))",
        false)]
    [InlineData("Steps.Use((object)d)", true)]
    [InlineData("Steps.Check((object)Value).Then(_ => Steps.Use((object)d))", true)]
    // This cast can run a conversion that the type of the value declares.
    [InlineData("Steps.Check((object)d).Then(_ => Steps.Use((string)d))", true)]
    public void Generate_Should_CheckTheCondition_When_AStepResultIsDynamic(string body, bool isMissing)
    {
        // arrange
        var test = CreateTest($"Steps.Give<dynamic>(4).Then(d => {body})", "0");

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
    [InlineData("Read(4) switch { var x => Steps.Take((object?)x == null ? 1 : 2) }")]
    [InlineData(
        "Pair switch { (var x, 3) when Number > 3 => Steps.Take((object?)x == null ? 1 : 2), _ => Steps.Take(1) }")]
    [InlineData(
        "Number switch { 7 when Try(out var x) => Steps.Take((object?)x == null ? 1 : 2), _ => Steps.Take(1) }")]
    [InlineData(
        "Items switch { List<object?> and [var x, ..] when Number > 3 => Steps.Take(x == null ? 1 : 2), _ => Steps.Take(1) }")]
    [InlineData("Read(4) switch { object and var x when Number > 3 => Steps.Hold(Same(x)), _ => Steps.Take(1) }")]
    [InlineData("from x in Steps.Give<dynamic?>(4) from y in Steps.Take((int)x.Length) select y")]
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
            [Step] public partial record Take(int Value) { private int Execute() => Value; }
            [Step] public partial record Composition
            {
                private IStep<int> Execute()
                {
                    return Flow.Validate(Steps.Take(1), Steps.Take(2)).Then((
            /* open a, b) => Steps.Take(a));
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
            [Step] public partial record Give<T>(T Value) { private T Execute() => Value; }
            [Step] public partial record {{record}}(IStep<@dynamic> Child)
            {
                private IStep<@dynamic> Execute() => Child.Then(x => Steps.Give(x));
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
            [Step] public partial record Give<T>(T Value) { private T Execute() => Value; }
            [Step] public partial record Same<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
            [Step] public partial record {{record}}(IStep<@dynamic> Child)
            {
                private IStep<@dynamic> Execute()
                    => Steps.Same(Child.Then(x => Steps.Give(x)))
                        .Then(x => Flow.WhenAll(Steps.Give<@dynamic>(x), Steps.Give(1)).Map((a, b) => a));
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
        "Flow.Using<dynamic, int>(Steps.Give<dynamic>(4), y => Steps.GiveLater<int>((int)y), y => Steps.CloseLater((int)y))")]
    [InlineData("Flow.WhenAll(Steps.Take((int)x), Steps.Give<dynamic>((object)x)).Map((a, b) => a)")]
    public void Generate_Should_NotBindAGeneratedMethodAtRunTime_When_ItTakesADynamicValue(string body)
    {
        // arrange
        var test = CreateTest($"Steps.Give<dynamic>(4).Then(x => {body})", "0");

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
    [InlineData("Steps.Label(Read(4), Steps.Take(1))")]
    [InlineData("Steps.Tag<int>(Flow.Ok<int>(1), new string('a', (int)Kind(x) - 2000))")]
    [InlineData(
        "Steps.Fail().OrElse(e => e switch { Fail.Denied when (int)Kind(x) > 9 => Steps.Take(1), _ => Steps.Take(2) })")]
    public void Generate_Should_NotBindAHelperAtRunTime_When_ItTakesADynamicValue(string body)
    {
        // arrange
        var test = CreateTest($"Read(4) is var x ? {body} : Steps.Take(1)", "0");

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

    private static CompilationTest CreateTest(string body, string plain, string readType = "dynamic")
    {
        var test = new CompilationTest(
            $$"""
            using System.Collections.Generic;
            using System.Linq;
            using System.Threading.Tasks;
            using Foam;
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
                private IStep<int> Execute() => Child.Then(x => Steps.Take(2000 + (int)x));
            }
            public sealed record Checked;
            [Step] public partial record Check([Post<Checked>] object Item) { private void Execute() { } }
            [Step] public partial record Use([Pre<Checked>] object Item) { private int Execute() => 1; }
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
            [Step] public partial record Label<T>(object Text, IStep<T> Child) { private IStep<T> Execute() => Child; }
            [Step] public partial record Tag<T>(IStep<T> Child, string Text) { private IStep<T> Execute() => Child; }
            [Step] public partial record ReadRow(int Value) { private Row Execute() => new(Value); }
            [Step] public partial record Fail
            {
                public sealed record Denied;
                private Result<int> Execute() => Flow.Error(new Denied());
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
            [Step] public partial record Take(int Value) { private int Execute() => Value; }
            [Step] public partial record GiveLater<T>(T Value)
            {
                private async ValueTask<T> Execute() { await Task.Yield(); return Value; }
            }
            [Step] public partial record Same<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
            [Step] public partial record Open(IStep<dynamic> Child)
            {
                private IStep<int> Execute() => Child.Then(x => Steps.Take((int)(x + 1)));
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
