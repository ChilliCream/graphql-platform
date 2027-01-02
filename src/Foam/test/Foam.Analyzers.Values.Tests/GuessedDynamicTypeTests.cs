using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Before the factories exist, C# binds a call on a step value to an extension method of that name, also when the value
/// has a member of that name that is dynamic. The type of the extension method must not replace the dynamic type.
/// </summary>
public sealed class GuessedDynamicTypeTests
{
    private const string Source = """
        using System;
        using System.Collections.Generic;
        using Foam;
        using static Foam.Flow;
        using static Probe.Get;
        using static Probe.SExtensions;

        namespace Probe;

        public static class BoxExtensions
        {
            public static int Tight(this Box box) => 9;
            public static long Wide(this Box box) => 9;
            public static string Text(this Box box) => "9";
            public static int Word(this Box box) => 9;
            public static int Run(this Box box) => 9;
            public static int Item(this Box box) => 9;
            public static int Slot(this Box box) => 9;
            public static int None(this Box box) => 9;
            public static (int A, int B) Pair(this Box box) => (9, 9);
            public static List<int> Many(this Box box) => [9];
            public static bool TryTight(this Box box, out int value) { value = 9; return true; }
            public static dynamic Loose(this Box box) => 9.5;
        }
        public static class Get
        {
            public static dynamic Hide(Box box) => box;
            public static string Kind(object? value) => "o" + value;
            public static string Kind(int value) => "n" + value;
            public static string Kind(string value) => "s" + value;
        }
        public static partial class S
        {
            [Step] public partial record GetBox(int Id) { private Box Execute() => new(Id); }
            [Step] public partial record Show(object? Value) { private string Execute() => Value + ":" + Value?.GetType().Name; }
        }
        [Step] public partial record Caller(int Id) { private IStep<string> Execute() => {BODY}; }
        """;

    private const string Box = """
        using System;
        using System.Collections.Generic;
        namespace Probe;
        public sealed record Box(int Size)
        {
            public dynamic Tight() => Size;
            public dynamic Wide() => Size;
            public dynamic Text() => Size;
            public dynamic Word() => "w" + Size;
            public dynamic Run => (Func<int>)(() => Size);
            public dynamic Item => Size;
            public dynamic Slot = Size;
            public dynamic? None() => null;
            public (dynamic A, int B) Pair() => (Size, 1);
            public List<dynamic> Many() => ["m" + Size];
            public bool TryTight(out dynamic value) { value = "t" + Size; return true; }
            public int Loose() => Size;
        }
        """;

    [Theory]
    [InlineData("GetBox(Id).Then(b => b.Tight() is var t ? Show((string)Kind(t)) : Show(0))")]
    // The extension method returns another type than the value has.
    [InlineData("GetBox(Id).Then(b => b.Wide() is var t ? Show((string)Kind(t)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Text() is var t ? Show((string)Kind(t)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Word() is var t ? Show((string)Kind(t)) : Show(0))")]
    // The member is a property or a field.
    [InlineData("GetBox(Id).Then(b => b.Run() is var t ? Show((string)Kind(t)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Item is var t ? Show((string)Kind(t)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Slot is var t ? Show((string)Kind(t)) : Show(0))")]
    // Another pattern declares the variable.
    [InlineData("GetBox(Id).Then(b => b.Tight() is int n ? Show(Kind(n)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Tight() is { } x ? Show((string)Kind(x)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Word() is { } x ? Show((string)Kind(x)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Tight() is object o ? Show(Kind(o)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Tight() is > 3 and var t ? Show((string)Kind(t)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.None() is var t ? Show((object?)t == null ? 1 : 2) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Pair() is (var t, _) ? Show((string)Kind(t)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => (b.Tight(), 1) is (var t, _) ? Show((string)Kind(t)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Tight() switch { var t when t > 3 => Show((string)Kind(t)), _ => Show(0) })")]
    [InlineData("GetBox(Id).Then(b => b.Word() switch { var t => Show((string)Kind(t)) })")]
    [InlineData("GetBox(Id).Then(b => Id switch { > 1 when b.Tight() is var t => Show((string)Kind(t)), _ => Show(0) })")]
    // The value comes from another variable.
    [InlineData("GetBox(Id).Then(b => b.Tight() is var t && t is var u ? Show((string)Kind(u)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Word() is var t && t is var u ? Show((string)Kind(u)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Tight() is var t && t + 1 is var u ? Show((string)Kind(u)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => Hide(b) is var d && d.Word() is var t ? Show((string)Kind(t)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.TryTight(out var t) ? Show((string)Kind(t)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Many() is var l ? Show((string)Kind(l[0])) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Many() is [var t, ..] ? Show((string)Kind(t)) : Show(0))")]
    // The extension method is dynamic and the member is not.
    [InlineData("GetBox(Id).Then(b => b.Loose() is var t ? Show(Kind(t)) : Show(0))")]
    // C# declares an object, though the value is dynamic. The two select another overload.
    [InlineData("GetBox(Id).Then(b => b.Tight() is object and var x ? Show((string)Kind(x)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Tight() is IComparable and var x ? Show((string)Kind(x)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Tight() switch { object and var x => Show((string)Kind(x)), _ => Show(0) })")]
    [InlineData("GetBox(Id).Then(b => (b.Tight(), 1) is var (x, _) ? Show((string)Kind(x)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => ((object)b.Tight(), 1) is var (x, _) ? Show((string)Kind(x)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Item is object and var x ? Show((string)Kind(x)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => (b.Item, 1) is var (x, _) ? Show((string)Kind(x)) : Show(0))")]
    [InlineData("GetBox(Id).Then(b => b.Tight() is object o && o is var x ? Show(Kind(x)) : Show(0))")]
    // The author states a static type.
    [InlineData("GetBox(Id).Map(b => (string)b.Word()).Then(t => Show(Kind(t)))")]
    [InlineData("from b in GetBox(Id) let t = (string)b.Word() from r in Show(Kind(t)) select r")]
    [InlineData("GetBox(Id).Map<Box, object>(b => b.Word()).Then(t => Show(Kind(t)))")]
    // The value is an argument.
    [InlineData("GetBox(Id).Then(b => Show((object)b.Word()))")]
    [InlineData("GetBox(Id).Then(b => new S.Show(b.Word()))")]
    [InlineData("GetBox(Id).Then(b => Show((string)Kind(b.Word())))")]
    public async Task Generate_Should_RunLikePlainCSharp_When_AnExtensionMethodHidesADynamicMember(string body)
    {
        // arrange
        var test = CreateTest(body);
        test.Add(Box, "Box.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        await AuthoredResult.AssertSameAsync<string>(run.Output, "Probe.Caller", 5);
    }

    [Theory]
    [InlineData("Library.S.GetBox(Id).Then(b => b.Tight() is var t ? Show((string)Kind(t)) : Show(0))")]
    [InlineData("Library.S.GetBox(Id).Then(b => b.Word() is { } x ? Show((string)Kind(x)) : Show(0))")]
    [InlineData("Library.S.GetBox(Id).Then(b => b.Item is var t ? Show((string)Kind(t)) : Show(0))")]
    public void Generate_Should_Compile_When_AReferencedStepGivesTheDynamicMember(string body)
    {
        // arrange
        var library = new CompilationTest(
            """
            using Foam;
            namespace Library;
            public static partial class S
            {
                [Step] public partial record GetBox(int Id) { private Probe.Box Execute() => new(Id); }
            }
            """,
            "Library");
        AddDynamicReferences(library);
        library.Add(Box, "Box.cs");
        var test = CreateTest(body, "using Library;\n");
        test.AddReference(library.Run().EmitReference());

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    // A Map or a let gives a value that the plan must name, as for a dynamic member that no extension method hides.
    [Theory]
    [InlineData("GetBox(Id).Map(b => b.Tight()).Then(t => Show((string)Kind(t)))")]
    [InlineData("GetBox(Id).Map(b => b.Word()).Then(t => Show((string)Kind(t)))")]
    [InlineData("GetBox(Id).Map(b => b.Item).Then(t => Show((string)Kind(t)))")]
    [InlineData("from b in GetBox(Id) let t = b.Word() from r in Show((string)Kind(t)) select r")]
    [InlineData("from b in GetBox(Id) let t = b.Item from r in Show((string)Kind(t)) select r")]
    public void Generate_Should_RejectTheComposition_When_AProjectionReadsADynamicMember(string body)
    {
        // arrange
        var test = CreateTest(body);
        test.Add(Box, "Box.cs");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Equal("FOAM222", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    private static CompilationTest CreateTest(string body, string imports = "")
    {
        var test = new CompilationTest(imports + Source.Replace("{BODY}", body));
        AddDynamicReferences(test);
        return test;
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
}
