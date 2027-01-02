using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CSharp.RuntimeBinder;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Another generator can supply the type of a matched value. C# does not know that type while Foam runs, but the
/// pattern can state it. As the type argument of a step that returns it, such a type is reported.
/// </summary>
public sealed partial class WrittenPatternTypeTests
{
    private const string Steps = """
        using Foam;
        using static Foam.Flow;

        namespace Stock;

        public interface IKnown;
        public class Known;
        public class Shape { public int Size => 2; }
        public sealed class Circle : Shape { public int Radius => 4; }
        public static partial class S
        {
            [Step] public partial record GetShape(int Id) { private Shape Execute() => Id > 1 ? new Circle() : new(); }
            [Step] public partial record Take(object? Input)
            {
                private string Execute() => Input + ":" + Input?.GetType().Name;
            }
            [Step] public partial record Hide(int Id) { private object Execute() => "hidden" + Id; }
            [Step] public partial record Num(int Id) { private string Execute() => "n" + Id; }
            [Step] public partial record Text(string Value) { private string Execute() => Value + Value.Length; }
            [Step] public partial record Keep<T>(T Value) { private T Execute() => Value; }
        }
        """;

    // Only the project of the composition knows the types of the other generator, which have 'Late' in their names.
    private const string Composition = """
        using System.Collections.Generic;
        using Foam;
        using Stock;
        using static App.SExtensions;
        using static Foam.Flow;
        using static Stock.SExtensions;

        namespace App;

        public static class Get
        {
            public static Late One() => new();
            public static Late? Maybe(int id) => id > 1 ? new() : null;
            public static T Any<T>() where T : new() => new();
            public static object Hidden() => new Late();
            public static dynamic Dyn() => new Late();
            public static LateBase Base() => new Late();
            public static object Heir() => new Heir();
            public static Known Known() => new Late();
            public static IKnown KnownFace() => new Late();
            public static LateNumber? Number(int id) => id > 1 ? new LateNumber() : null;
            public static List<Late> Many() => [new()];
            public static string NameOf<T>(T value) => typeof(T).Name;
            public static string Pick(object? value) => "object";
            public static string Pick(Known value) => "known";
            public static string Pick(LateNumber value) => "number";
            public static string Pick(Late value) => "late";
        }
        public interface IHeir : ILateSized;
        public sealed class Heir : LateBase, IHeir { public int Own => 8; }
        public sealed record Lost(int Id) : ILate;
        public static partial class S
        {
            [Step] public partial record Lose(int Id) { private Result<string> Execute() => Error(new Lost(Id)); }
            [Step] public partial record TakeLate(Late Input) { private string Execute() => "late" + Input; }
        }
        [Step] public partial record Caller(int Id)
        {
            private const int Limit = 3;
            private string? Name => Id > 1 ? "ab" : null;
            private T Same<T>(T value) => value;
            private List<T> Wrap<T>(T value) => [value];
            private IStep<string> Execute() => {BODY};
        }
        """;

    public static MatrixTheoryData<string, bool> WrittenTypes
        => new(
            [
                "Get.One() is Late t ? Take(t) : Take(0)",
                "Get.One() is Late t ? TakeLate(t) : Take(0)",
                "Get.One() is Late { } t ? TakeLate(t) : Take(0)",
                "Get.One() is global::App.Late t ? TakeLate(t) : Take(0)",
                "Get.One() is not Late t ? Take(0) : Take(t)",
                "Get.Maybe(Id) is Late t ? TakeLate(t) : Take(0)",
                "Get.Maybe(Id) is not Late t ? Take(0) : TakeLate(t)",
                "Get.One() switch { Late t => TakeLate(t), _ => Take(0) }",
                "Get.Maybe(Id) switch { Late t when Id > 2 => TakeLate(t), _ => Take(0) }",
                "Get.Any<Late>() is Late t ? TakeLate(t) : Take(0)",
                "Get.Any<Late>() is not Late t ? Take(0) : Take(t)",
                "new Late() is Late t ? TakeLate(t) : Take(0)",
                "new Late() switch { Late t => Take(t), _ => Take(0) }",
                "Get.One() is Late t ? Num(1).Map(n => n + t) : Take(0)",
                "Hide(Id).Then(o => o is not Late t ? Take(o) : Take(t))",
                // The variable has the name of a type that C# does not know.
                "Get.One() is Late Late ? TakeLate(Late) : Take(0)",
                "Get.One() is not Late Late ? Take(0) : Take(Late.N)",
                "Get.One() is Late Late && Late.N > 1 ? TakeLate(Late) : Take(0)",
                "Get.One() is Late Late ? Num(1).Map(n => n + Late) : Take(0)",
                "Get.One() is Late t && Id is int Late ? Take(\"\" + t + Late) : Take(0)",
                "Get.One() switch { Late Late => TakeLate(Late), _ => Take(0) }",
                "Get.Hidden() is Late Late ? Text(Get.Pick(Late)) : Num(0)",
                // C# cannot infer the type of the call either.
                "Same(Get.One()) is Late t ? TakeLate(t) : Take(0)",
                "Same(Get.One()) is not Late t ? Take(0) : Take(t)",
                "Same(Get.Maybe(Id)) switch { Late t => TakeLate(t), _ => Take(0) }"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(WrittenTypes))]
    public Task Run_Should_GiveTheValueOfCSharp_When_ThePatternStatesTheTypeOfAnUnknownValue(
        string body,
        bool isReferenced)
        => AssertSameAsync(body, isReferenced);

    public static MatrixTheoryData<string, string, bool> UnstatedTypes
        => new(
            ["Get.One()", "Same(Get.One())"],
            [
                "{VALUE} is var t ? Take(t) : Take(0)",
                "{VALUE} is { } t ? Take(t) : Take(0)",
                "{VALUE} switch { { } t => Take(t), _ => Take(0) }"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(UnstatedTypes))]
    public void Generate_Should_RejectTheChoice_When_ThePatternDoesNotStateTheType(
        string value,
        string body,
        bool isReferenced)
    {
        // arrange
        var choice = body.Replace("{VALUE}", value);

        // act
        var (output, run, _) = Run(choice, isReferenced);

        // assert
        var token = TestContext.Current.CancellationToken;
        var error = Assert.Single(run.Diagnostics);
        Assert.Equal("FOAM201", error.Id);
        Assert.Equal(choice, error.Location.SourceTree!.GetText(token).ToString(error.Location.SourceSpan));
        Assert.Equal(
            $"'App.Caller' cannot compose '{choice}'. "
                + $"'{(body.Contains("switch") ? "SwitchExpression" : "ConditionalExpression")}' has no plan node for "
                + "this use. Move the work into a leaf returning a value or a 'Result<T>'. Compose that leaf at this "
                + "site. Do not cast the expression to 'IStep<T>' to hide its shape. See "
                + "https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam "
                + "package.",
            error.GetMessage());
        Assert.DoesNotContain(
            output.GetDiagnostics(token),
            static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    public static MatrixTheoryData<string, bool> UnusedTypes
        => new(
            [
                "Same(Get.Maybe(Id)) is null ? Take(1) : Take(0)",
                "Same(Get.Maybe(Id)) is { } t ? Take(1) : Take(0)",
                "Same(Get.Maybe(Id)) switch { null => Take(1), _ => Take(0) }"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(UnusedTypes))]
    public Task Run_Should_GiveTheValueOfCSharp_When_NoBranchTakesTheUnknownValue(string body, bool isReferenced)
        => AssertSameAsync(body, isReferenced);

    [Theory]
    [InlineData("Keep<Late>(Get.One()).Then(q => Take(q))", "Keep<Late>(Get.One())")]
    [InlineData("Get.One() is Late t ? Keep<Late>(t).Then(q => TakeLate(q)) : Take(0)", "Keep<Late>(t)")]
    [InlineData("from q in Keep<global::App.Late>(new()) from r in Take(q) select r", "Keep<global::App.Late>(new())")]
    public void Generate_Should_NameTheTypeArgument_When_AStepReturnsAnUnknownType(string body, string call)
    {
        // act
        var (output, run, _) = Run(body, isReferenced: false);

        // assert
        var token = TestContext.Current.CancellationToken;
        var error = Assert.Single(run.Diagnostics);
        Assert.Equal("FOAM206", error.Id);
        Assert.Equal(call, error.Location.SourceTree!.GetText(token).ToString(error.Location.SourceSpan));
        var argument = call[(call.IndexOf('<') + 1)..call.IndexOf('>')];
        Assert.Equal(
            $"Foam does not know the type argument '{argument}' of '{call}' in 'App.Caller'. Another source generator "
                + "can declare it, but source generators do not see each other's code. "
                + $"Declare '{argument}' in your own code, or write a type argument that Foam knows, such as 'object'. "
                + "See https://chillicream.com/docs/foam/diagnostics/foam206 or docs/diagnostics/foam206.md in the "
                + "Foam package.",
            error.GetMessage());
        Assert.DoesNotContain(
            output.GetDiagnostics(token),
            static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    // Foam finds no factory for the call of a referenced step.
    [Fact]
    public void Generate_Should_RejectTheCall_When_AReferencedStepReturnsAnUnknownType()
    {
        // arrange
        const string call = "Keep<Late>(Get.One())";
        const string body = call + ".Then(q => Take(q))";

        // act
        var (output, run, _) = Run(body, isReferenced: true);

        // assert
        var error = Assert.Single(run.Diagnostics);
        Assert.Equal("FOAM201", error.Id);
        var span = error.Location.SourceSpan;
        Assert.Equal(call, Composition.Replace("{BODY}", body).Substring(span.Start, span.Length));
        Assert.StartsWith(
            $"'App.Caller' cannot compose '{call}'. 'InvocationExpression' has no plan node for this use. ",
            error.GetMessage());
        Assert.DoesNotContain(
            output.GetDiagnostics(TestContext.Current.CancellationToken),
            static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    // The advice of the message for a local step.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Run_Should_GiveTheValueOfCSharp_When_TheTypeArgumentIsKnown(bool isReferenced)
        => AssertSameAsync("Keep<object>(Get.One()).Then(q => Take(q))", isReferenced);

    public static MatrixTheoryData<(string Value, string Type), string, bool> KnownValues
        => new(
            [
                ("Get.Hidden()", "Late"),
                ("Get.Known()", "Late"),
                ("Get.KnownFace()", "Late"),
                ("Get.Number(Id)", "LateNumber")
            ],
            [
                "{VALUE} is {TYPE} t ? Text(Get.Pick(t)) : Num(0)",
                "{VALUE} is {TYPE} { } t ? Text(Get.NameOf(t)) : Num(0)",
                "{VALUE} is not {TYPE} t ? Num(0) : Text(Get.Pick(t) + Get.NameOf(t))",
                "{VALUE} is {TYPE} t ? Num(1).Map(n => n + Get.Pick(t)) : Num(0)",
                "{VALUE} is {TYPE} t && Get.Pick(t) != \"object\" ? Text(Get.Pick(t)) : Num(0)",
                "{VALUE} switch { {TYPE} t => Text(Get.Pick(t)), _ => Num(0) }",
                "{VALUE} switch { {TYPE} t when Id > 2 => Text(Get.NameOf(t)), _ => Num(0) }"
            ],
            [false, true]);

    // The overload and the type argument show the type of the variable.
    [Theory]
    [MemberData(nameof(KnownValues))]
    public Task Run_Should_GiveTheVariableTheWrittenType_When_TheValueHasAKnownType(
        (string Value, string Type) matched,
        string body,
        bool isReferenced)
        => AssertSameAsync(body.Replace("{VALUE}", matched.Value).Replace("{TYPE}", matched.Type), isReferenced);

    public static MatrixTheoryData<string, bool> ReadVariables
        => new(
            [
                "Keep<object>(Get.One()).Then(o => o is Late t ? Take(Get.Pick(t)) : Take(0))",
                "Keep<object>(Get.One()).Then(o => o is not Late t ? Take(0) : Take(Get.NameOf(t)))",
                "Keep<object>(Get.One()).Then(o => o switch { Late t => Take(Get.Pick(t)), _ => Take(0) })",
                "Hide(Id).Then(o => o is Late t ? Take(t) : Take(o))",
                "Lose(Id).OrElse(e => e switch { ILate t => Take(Get.NameOf(t) + t), _ => Take(0) })",
                "Get.Number(Id) is LateNumber t ? Num(t.Value) : Num(0)"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(ReadVariables))]
    public Task Run_Should_GiveTheVariableTheWrittenType_When_ACompositionReadsIt(string body, bool isReferenced)
        => AssertSameAsync(body, isReferenced);

    public static MatrixTheoryData<string, string, bool> DynamicValues
        => new(
            // C# does not know the first type while Foam runs, and knows the second one.
            ["LateBase", "Known"],
            [
                "Get.Dyn() is {TYPE} t ? Text(Get.Pick(t) + Get.NameOf(t)) : Num(0)",
                "Get.Dyn() is not {TYPE} { } t ? Num(0) : Text(Get.Pick(t) + Get.NameOf(t))",
                "Get.Dyn() is {TYPE} t && Get.Pick(t) == \"known\" ? Text(Get.Pick(t)) : Num(0)",
                "Get.Dyn() is {TYPE} t ? Num(1).Map(n => n + Get.Pick(t)) : Num(0)",
                "Get.Dyn() is {TYPE} t ? Get.Pick(t) is { } u ? Text(u + Get.Pick(t)) : Num(1) : Num(0)",
                "Get.Dyn() is {TYPE} t ? Num(0) : (Id > 0 && false ? Text(Get.Pick(t)) : Num(1))",
                "Get.Dyn() switch { {TYPE} t => Text(Get.Pick(t) + Get.NameOf(t)), _ => Num(0) }",
                "Get.Dyn() switch { {TYPE} t when Get.Pick(t) == \"known\" => Text(Get.Pick(t)), _ => Num(0) }",
                "Id switch { > 1 when Get.Dyn() is {TYPE} t => Text(Get.Pick(t)), _ => Num(1) }",
                "Keep<object>(Get.One()).Then<object, string>((dynamic x) => x is {TYPE} t ? Text(Get.Pick(t)) : Num(0))",
                "Keep<object>(Get.One()).Then<object, string>((dynamic x) => x switch { {TYPE} t => Text(Get.Pick(t)), _ => Num(0) })"
            ],
            [false, true]);

    // The value is a Late, which another overload takes. A call with a dynamic argument would pick that one at run time.
    [Theory]
    [MemberData(nameof(DynamicValues))]
    public Task Run_Should_GiveTheVariableTheWrittenType_When_TheValueIsDynamic(
        string type,
        string body,
        bool isReferenced)
        => AssertSameAsync(body.Replace("{TYPE}", type), isReferenced);

    // The plan states the type of the value with its full name.
    [Theory]
    [InlineData("Get.Many()", false)]
    [InlineData("Get.Many()", true)]
    [InlineData("Same(Get.Many())", false)]
    [InlineData("Same(Get.Many())", true)]
    [InlineData("Wrap(Get.One())", false)]
    [InlineData("Wrap(Get.One())", true)]
    public async Task Run_Should_KeepTheTypeOfTheValue_When_ThePatternStatesTheSameType(string value, bool isReferenced)
    {
        var plan = await AssertSameAsync($"{value} is List<Late> t ? Num(t.Count) : Num(0)", isReferenced);
        Assert.Contains("PlanNode.Parameter<global::System.Collections.Generic.List<Late>>(\"t\",", plan);
    }

    private static async Task<string> AssertSameAsync(string body, bool isReferenced, string? allowed = null)
    {
        var (output, run, library) = Run(body, isReferenced);
        Assert.Empty(run.Diagnostics);
        Assert.Empty(
            output
                .GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning && diagnostic.Id != allowed));
        foreach (var id in new[] { 0, 2, 5 })
        {
            await AuthoredResult.AssertSameAsync<string>(output, library, "App.Caller", id);
        }
        return run.GeneratedSources.Single(static file => file.HintName.StartsWith("Foam.PlanNodes.App.Caller"))
            .SourceText.ToString();
    }

    private static (Compilation Output, GeneratorRunResult Run, byte[]? Library) Run(string body, bool isReferenced)
    {
        var token = TestContext.Current.CancellationToken;
        var composition = Composition.Replace("{BODY}", body);
        var test = new CompilationTest(isReferenced ? composition : Steps);
        byte[]? image = null;
        if (isReferenced)
        {
            var library = new CompilationTest(Steps, "Library").Run();
            library.AssertValid();
            using var stream = new MemoryStream();
            Assert.True(library.Output.Emit(stream, cancellationToken: token).Success);
            image = stream.ToArray();
            test.AddReference(MetadataReference.CreateFromImage(image));
        }
        else
        {
            test.Add(composition, "Composition.cs");
        }
        // What C# needs for a dynamic value.
        test.AddReference(MetadataReference.CreateFromFile(typeof(DynamicAttribute).Assembly.Location));
        test.AddReference(MetadataReference.CreateFromFile(typeof(Binder).Assembly.Location));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new FoamGenerator().AsSourceGenerator(), new LateTypeGenerator().AsSourceGenerator()],
            parseOptions: (CSharpParseOptions)test.Compilation.SyntaxTrees[0].Options);
        driver = driver.RunGeneratorsAndUpdateCompilation(test.Compilation, out var output, out _, token);
        return (output, driver.GetRunResult().Results[0], image);
    }

    private sealed class LateTypeGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
            => context.RegisterSourceOutput(
                context.CompilationProvider,
                static (production, _) =>
                    production.AddSource(
                        "Late.g.cs",
                        """
                        namespace App;

                        public interface ILate;
                        public interface ILateSized { int Size => 5; }
                        public class LateBase : Stock.Known, Stock.IKnown
                        {
                            public int N => 3;
                            public string Name => "nm";
                        }
                        public sealed class Late : LateBase, ILate
                        {
                            public void Deconstruct(out Late late, out int number) { late = this; number = N; }
                        }
                        public struct LateNumber { public int Value => 6; }
                        public static class LateNumbers { public const int Three = 3; }
                        """));
    }
}
