using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A pattern variable can name a part of the matched value. When another generator supplies the type of that part, Foam
/// does not know it, and the type of the whole value is not the type of the part.
/// </summary>
public sealed class PatternPartTypeTests
{
    private const string Source = """
        using System.Collections.Generic;
        using Foam;
        using static Foam.Flow;
        using static Probe.SExtensions;

        namespace Probe;

        public sealed class Box<T>
        {
            public Late Other = null!;
            public string Known = "";
            public Box<T>? Next;
        }
        public static class Get
        {
            public static Box<Late> Boxed() => new();
            public static List<Late> List() => [];
            public static Late One() => null!;
            public static object Any() => 1;
            public static Pair Two() => new(new Late(), 2);
            public static object Hidden() => Two();
        }
        public sealed record Pair(Late A, int B);
        public static partial class S
        {
            [Step] public partial record Take(object? Input)
            {
                private string Execute() => Input + ":" + Input?.GetType().Name;
            }
            [Step] public partial record TakeLate(Late Input) { private string Execute() => "late" + Input; }
            [Step] public partial record Fail(int Id) { private Result<string> Execute() => Error(Get.Two()); }
            [Step] public partial record Hide(int Id) { private object Execute() => Get.Hidden(); }
            [Step] public partial record Keep<T>(T Value) { private T Execute() => Value; }
            [Step] public partial record Name<T>(T Value) { private string Execute() => typeof(T).Name + Value; }
        }
        [Step] public partial record Caller(int Id) { private IStep<string> Execute() => {BODY}; }
        """;

    // What C# needs for a dynamic value.
    private static readonly MetadataReference[] s_dynamic =
    [
        MetadataReference.CreateFromFile(typeof(DynamicAttribute).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(Microsoft.CSharp.RuntimeBinder.Binder).Assembly.Location)
    ];

    [Theory]
    [InlineData("Get.Boxed() is { Other: var t } ? Take(t) : Take(1)")]
    [InlineData("Get.Boxed() is { Other: { } t } ? Take(t) : Take(1)")]
    [InlineData("Get.Boxed() is { Next.Other: var t } ? Take(t) : Take(1)")]
    [InlineData("Get.Boxed() is { Known: var k, Other: var t } ? Take(k + t) : Take(1)")]
    [InlineData("Get.List() is [var t, ..] ? Take(t) : Take(1)")]
    [InlineData("(Get.One(), 1) is (var t, _) ? Take(t) : Take(1)")]
    [InlineData("(Get.One(), 1) is var (t, _) ? Take(t) : Take(1)")]
    [InlineData("Get.Boxed() switch { { Other: var t } => Take(t), _ => Take(1) }")]
    [InlineData("Take(1).Then(x => Get.Boxed() is { Other: var t } ? Take(t) : Take(x))")]
    public void Generate_Should_Reject_When_AnotherGeneratorSuppliesTheTypeOfThePart(string body)
    {
        // act
        var (output, run) = Run(body);

        // assert
        var error = Assert.Single(run.Diagnostics);
        Assert.Equal("FOAM201", error.Id);
        Assert.DoesNotContain(
            run.GeneratedSources,
            static file => file.HintName.StartsWith("Foam.PlanNodes.Probe.Caller"));
        Assert.Empty(FindErrors(output));
    }

    [Theory]
    [InlineData("Get.Hidden() is Pair { A: var t } ? Take(t) : Take(1)")]
    [InlineData("Get.Hidden() is Pair { A: { } t } ? Take(t.ToString()) : Take(1)")]
    [InlineData("Get.Hidden() is Pair (var t, _) ? Take(t) : Take(1)")]
    [InlineData("Get.Hidden() switch { Pair { A: var t } => Take(t), _ => Take(1) }")]
    [InlineData("Take(1).Then(x => Get.Hidden() is Pair { A: var t } ? Take(t) : Take(x))")]
    [InlineData("Fail(Id).OrElse(e => e switch { Pair { A: var t } => Take(t), _ => Take(1) })")]
    public Task Generate_Should_KeepTheTypeObject_When_TheWholeValueIsAnObject(string body)
        => AssertSameResultAsync(body);

    [Theory]
    [InlineData("Get.Hidden() is Pair { A: Late t } ? TakeLate(t) : Take(1)")]
    [InlineData("Get.Hidden() is Pair { A: Late { } t } ? TakeLate(t) : Take(1)")]
    [InlineData("Get.Hidden() is Pair { A: Late t } ? Take((t, 1)) : Take(1)")]
    [InlineData("Get.Hidden() switch { Pair { A: global::Probe.Late t } => TakeLate(t), _ => Take(1) }")]
    [InlineData("Get.Two() is { A: Late t } ? TakeLate(t) : Take(1)")]
    [InlineData("Fail(Id).OrElse(e => e switch { Pair { A: Late t } => TakeLate(t), _ => Take(1) })")]
    public Task Generate_Should_UseTheWrittenType_When_AnotherGeneratorSuppliesIt(string body)
        => AssertSameResultAsync(body);

    [Theory]
    [InlineData("Hide(1).Then(o => o is Pair { A: Late t } ? Keep<Late>(t).Then(q => Take(q)) : Take(1))")]
    [InlineData("Get.Two() is { A: Late t } ? Keep<Late>(t).Then(q => Take(q)) : Take(1)")]
    [InlineData("Keep<Late>(Get.One()).Then(q => Take(q))")]
    [InlineData("from q in Keep<Late>(new Late()) from r in TakeLate(q) select r")]
    public void Generate_Should_Reject_When_AnotherGeneratorSuppliesTheValueTypeOfAStep(string body)
    {
        // act
        var (output, run) = Run(body);

        // assert
        var error = Assert.Single(run.Diagnostics);
        Assert.Equal("FOAM206", error.Id);
        Assert.DoesNotContain(
            run.GeneratedSources,
            static file => file.HintName.StartsWith("Foam.PlanNodes.Probe.Caller"));
        Assert.Empty(FindErrors(output));
    }

    [Theory]
    [InlineData("Name<Late>(new Late())")]
    [InlineData("Hide(1).Then(o => o is Pair { A: Late t } ? Keep<object>(t).Then(q => Take(q)) : Take(1))")]
    public Task Generate_Should_Compose_When_TheTypeOfAnotherGeneratorIsNotTheValueTypeOfTheStep(string body)
        => AssertSameResultAsync(body);

    [Theory]
    [InlineData("(dynamic)Get.Hidden() is Pair { A: Late t } ? Take((object)t) : Take(1)")]
    [InlineData("(dynamic)Get.Hidden() is Pair { A: Late { } t } ? TakeLate(t) : Take(1)")]
    [InlineData("(dynamic)Get.Hidden() is Pair(Late t, int n) ? Take((t, n)) : Take(1)")]
    [InlineData("(dynamic)Get.Hidden() switch { Pair { A: Late t } => TakeLate(t), _ => Take(1) }")]
    public Task Generate_Should_UseTheWrittenType_When_TheWholeValueIsDynamic(string body)
        => AssertSameResultAsync(body, s_dynamic);

    [Theory]
    [InlineData("(dynamic)Get.Hidden() is Pair { A: var t } ? Take((object)t) : Take(1)")]
    [InlineData("(dynamic)Get.Hidden() is Pair { A: { } t } ? Take((object)t) : Take(1)")]
    public void Generate_Should_Reject_When_NothingStatesTheTypeOfAPartOfADynamicValue(string body)
    {
        // act
        var (output, run) = Run(body, s_dynamic);

        // assert
        Assert.Equal("FOAM201", Assert.Single(run.Diagnostics).Id);
        Assert.Empty(FindErrors(output));
    }

    [Theory]
    [InlineData("Get.Boxed() is { Other: var t } ? Take(2) : Take(1)")]
    [InlineData("Get.Boxed() is { Known: var t } ? Take(t) : Take(1)")]
    [InlineData("Get.Boxed() is { Next: { } t } ? Take(t.Known) : Take(1)")]
    [InlineData("Get.Boxed() is var t ? Take(t) : Take(1)")]
    [InlineData("Get.Any() is Late t ? Take(t) : Take(1)")]
    [InlineData("Get.Boxed() switch { { Known: var k, Other: var t } => Take(k), _ => Take(1) }")]
    public void Generate_Should_Compose_When_TheTypeOfTheVariableIsKnownOrNotNeeded(string body)
    {
        // act
        var (output, run) = Run(body);

        // assert
        Assert.Empty(run.Diagnostics);
        Assert.Contains(run.GeneratedSources, static file => file.HintName.StartsWith("Foam.PlanNodes.Probe.Caller"));
        Assert.Empty(FindErrors(output));
    }

    [Theory]
    [InlineData("(dynamic)Get.Any() is not { } t ? Take(1) : Take((object)t)")]
    [InlineData("(dynamic)Get.Any() is not (not { } t) ? Take((object)t) : Take(1)")]
    [InlineData("Take(1).Then(x => (dynamic)x is not { } t ? Take(1) : Take((object)t))")]
    public void Generate_Should_Compose_When_AVariableBelowNotNamesTheWholeDynamicValue(string body)
    {
        // act
        var (output, run) = Run(body, s_dynamic);

        // assert
        Assert.Empty(run.Diagnostics);
        Assert.Contains(run.GeneratedSources, static file => file.HintName.StartsWith("Foam.PlanNodes.Probe.Caller"));
        Assert.Empty(FindErrors(output));
    }

    private static Task AssertSameResultAsync(string body, params MetadataReference[] references)
    {
        var (output, run) = Run(body, references);
        Assert.Empty(run.Diagnostics);
        Assert.Empty(FindErrors(output));
        return AuthoredResult.AssertSameAsync<string>(output, "Probe.Caller", 5);
    }

    private static IEnumerable<Diagnostic> FindErrors(Compilation output)
        => output
            .GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

    private static (Compilation Output, GeneratorRunResult Run) Run(string body, params MetadataReference[] references)
    {
        var compilation = new CompilationTest(Source.Replace("{BODY}", body)).Compilation.AddReferences(references);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new FoamGenerator().AsSourceGenerator(), new LateTypeGenerator().AsSourceGenerator()],
            parseOptions: (CSharpParseOptions)compilation.SyntaxTrees.Single().Options);
        driver = driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out var output,
            out _,
            TestContext.Current.CancellationToken);
        return (output, driver.GetRunResult().Results[0]);
    }

    private sealed class LateTypeGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
            => context.RegisterSourceOutput(
                context.CompilationProvider,
                static (production, _) =>
                    production.AddSource("Late.g.cs", "namespace Probe; public sealed class Late { }"));
    }
}
