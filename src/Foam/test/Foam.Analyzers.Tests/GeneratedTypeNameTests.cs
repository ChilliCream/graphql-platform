using Foam.Analyzers.Analysis;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public class GeneratedTypeNameTests
{
    [Theory]
    [InlineData("Box")]
    [InlineData("(int Count, Box Item)")]
    public void Generate_Should_ReportAFoamDiagnostic_When_ATypeCannotBeNamed(string type)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            file record Box;
            [Step] internal partial record Read { private {{type}} Execute() => throw new System.Exception(); }
            """);

        // act
        var run = test.Run();

        // assert
        AssertSignatureRejection(run, type);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_Should_ReportAFoamDiagnostic_When_AFailureTypeIsFileLocal(bool withCaller)
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            file record E;
            [Step] internal partial record Read { private Result<int> Execute() => Flow.Error(new E()); }
            [Step] internal partial record Valid { private int Execute() => 1; }
            """);
        if (withCaller)
        {
            test.Add("using Foam; [Step] internal partial record Caller { private IStep<int> Execute() => Steps.Read(); }", "Caller.cs");
        }

        // act
        var run = test.Run(allowAuthoredErrors: withCaller);

        // assert
        AssertSignatureRejection(run, "Flow.Error(new E())");
    }

    [Fact]
    public void Generate_Should_DeclareTheReferenceAlias_When_TheAuthoredTypeComesFromAnotherFilesGlobalUsing()
    {
        // arrange
        var test = new CompilationTest("using Foam; [Step] internal partial record Read { private Box Execute() => new(); }",
            reference: PayloadReference());
        test.Add("extern alias Payload; global using Box = Payload::Library.Box;", "Alias.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var source = Assert.Single(run.Result.GeneratedSources, item => item.HintName == "Foam.Leaf.Read.g.cs").SourceText.ToString();
        Assert.Contains("extern alias Payload;", source);
        Assert.Contains("Payload::Library.Box", source);
    }

    private static void AssertSignatureRejection(RunResult run, string site)
    {
        Assert.Null(run.Result.Exception);
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM222", issue.Id);
        var tree = run.Input.SyntaxTrees.Single(source => source.FilePath == issue.Location.GetLineSpan().Path);
        Assert.Equal(site, tree.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
        Assert.DoesNotContain(run.Output.GetDiagnostics(TestContext.Current.CancellationToken), diagnostic =>
            diagnostic.Severity >= DiagnosticSeverity.Warning && diagnostic.Location.SourceTree is { } source
            && !run.Input.ContainsSyntaxTree(source));
        Assert.DoesNotContain(run.Result.GeneratedSources, source => source.SourceText.ToString().Contains("record Read"));
    }

    [Theory]
    [InlineData("new Box(x)")]
    [InlineData("(x, new Box(x))")]
    [InlineData("new { Value = x }")]
    public void Generate_Should_RejectTheProjection_When_TheSlotTypeIsNotNameable(
        string projection)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            file record Box(int Value);
            [Step] public partial record A(int X) { private int Execute() => X; }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => (from x in Steps.A(1) let t = {{projection}} select t).Map(t => 1);
            }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Null(run.Result.Exception);
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM222", issue.Id);
        Assert.Equal(projection, issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
        Assert.DoesNotContain(run.Output.GetDiagnostics(TestContext.Current.CancellationToken), diagnostic =>
            diagnostic.Severity >= DiagnosticSeverity.Warning && diagnostic.Location.SourceTree is { } source
            && !run.Input.ContainsSyntaxTree(source));
        Assert.Contains(run.Result.GeneratedSources, source => source.HintName == "Foam.RejectedPlan.Read.0.g.cs");
        Assert.DoesNotContain(run.Result.GeneratedSources, source => source.HintName == "Foam.PlanNodes.Read.0.g.cs");
    }

    [Fact]
    public void Generate_Should_UseTheExternAlias_When_TheLeafAndRootReturnAnAliasedType()
    {
        // arrange
        var test = new CompilationTest(
            """
            extern alias /* authored trivia */ Payload;
            using Foam;
            using Box = Payload::Library.Box;
            [Step] internal partial record Read { private Box Execute() => new(); }
            [Step] internal partial record Compose { private IStep<Box> Execute() => Steps.Read(); }
            """, reference: PayloadReference());

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Contains("Payload::Library.Box", run.GetSource("Foam.PlanNodes.Compose.0"));
    }

    [Theory]
    [InlineData("(x, x + 1)", "t.Item1 + t.Item2")]
    [InlineData("(a: x, @class: x + 1)", "t.a + t.@class")]
    [InlineData("(x, (x, x + 1))", "t.Item1 + t.Item2.Item2")]
    public void Generate_Should_WriteAValidTupleType_When_AQueryLetIsConsumedByMap(string value, string projection)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            [Step] public partial record A(int X) { private int Execute() => X; }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => (from x in Steps.A(1) let t = {{value}} select t).Map(t => {{projection}});
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_KeepTupleSlots_When_TypedRecoveryPreservesThem()
    {
        // arrange
        var test = TypedRecovery("(x, x + 1)", "(0, 0)", "value.Item1 + value.Item2");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_RejectAnonymousSlots_When_TypedRecoveryPreservesThem()
    {
        // arrange
        var test = TypedRecovery("new { A = x }", "new { A = 0 }", "value.A");

        // act
        var run = test.Run();

        // assert
        Assert.Null(run.Result.Exception);
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM222", issue.Id);
        Assert.Contains("anonymous type", issue.GetMessage());
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
    }

    private static CompilationTest TypedRecovery(string source, string fallback, string projection)
    {
        return new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            public record Missing;
            [Step] public partial record Read(int X)
            {
                private Result<int> Execute() => X > 0 ? Ok(X) : Error(new Missing());
            }
            [Step] public partial record Compose(int X)
            {
                private IStep<int> Execute() => Steps.Read(X).Map(x => {{source}})
                    .OrElse(failure => failure switch { Missing => Ok({{fallback}}), _ => failure }).Map(value => {{projection}});
            }
            """);
    }

    [Fact]
    public void Generate_Should_SuggestAConcreteCast_When_AQuerySlotIsDynamic()
    {
        // arrange
        const string source = """
            using Foam;
            [Step] public partial record A(int X) { private int Execute() => X; }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => from x in Steps.A(1) let d = (dynamic)x from y in Steps.A((int)d) select y;
            }
            """;
        var reference = MetadataReference.CreateFromFile(typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location);

        // act
        var rejected = new CompilationTest(source, reference: reference).Run();
        var corrected = new CompilationTest(source.Replace("(dynamic)x", "(int)x", StringComparison.Ordinal)).Run();

        // assert
        var issue = Assert.Single(rejected.GeneratorDiagnostics);
        Assert.Equal("FOAM222", issue.Id);
        Assert.Contains("Generated code cannot use 'dynamic'", issue.GetMessage());
        Assert.Contains("Use a static type for the value.", issue.GetMessage());
        corrected.AssertValid();
    }

    [Theory]
    [InlineData("Steps.Val(Payload::Library.Box.Create())")]
    [InlineData("Steps.Val<Payload::Library.Box>(Payload::Library.Box.Create())")]
    public void Generate_Should_UseTheAliasedResult_When_ACompositionCallsAGenericLeaf(string call)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            extern alias Payload;
            using Foam;
            [Step] public partial record Val<T>(T Value) { private T Execute() => Value; }
            [Step] public partial record Compose { private IStep<int> Execute() => {{call}}.Map(x => x.Value); }
            """, reference: PayloadReference());

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_PreserveTheErrorIdentity_When_TheCallerAndLeafAreInDifferentFiles()
    {
        // arrange
        var test = new CompilationTest("""
            extern alias Payload;
            using Foam;
            [Step] public partial record Read { private Result<int> Execute() => Flow.Error(new Payload::Library.Box()); }
            """, reference: PayloadReference());
        test.Add("""
            extern alias Payload;
            using Foam;
            [Step] public partial record Handle { private IStep<int> Execute() => Steps.Read().OrElse(failure => failure switch { Payload::Library.Box => Flow.Ok(1), _ => failure }); }
            """, "Handle.cs");
        test.Add("using Foam; [Step] public partial record Pass { private IStep<int> Execute() => Steps.Read(); }", "Pass.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("[Pre<Condition>] int X", "", "Pre<Condition>")]
    [InlineData("int X", "[return: Proves<Condition>]", "Proves<Condition>")]
    public void Generate_Should_ReportAFoamDiagnostic_When_AConditionTypeIsFileLocal(string input, string attribute, string site)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            file record Condition;
            [Step] internal partial record Read({{input}}) { {{attribute}} private int Execute() => X; }
            """);

        // act
        var run = test.Run();

        // assert
        AssertSignatureRejection(run, site);
    }

    [Fact]
    public void Generate_Should_KeepTheDeclaration_When_AGenericCallUsesAFileLocalType()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            file record Row(int Value);
            [Step] public partial record Val<T>(T Value) { private T Execute() => Value; }
            [Step] public partial record Read { private IStep<int> Execute() => Steps.Val(new Row(1)).Map(row => row.Value); }
            [Step] public partial record Caller { private IStep<int> Execute() => Steps.Read(); }
            """);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM222", issue.Id);
        Assert.Equal("Steps.Val(new Row(1))", issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
        Assert.Contains("Foam.RejectedPlan.Read.0.g.cs", run.Result.GeneratedSources.Select(static output => output.HintName));
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken).Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_Should_UseAnUnsharedAlias_When_TwoReferencesShareAnotherAlias(bool reverse)
    {
        // arrange
        var first = new CompilationTest("namespace Library; public record Value;", name: "ValueLibrary")
            .Run().EmitReference().WithAliases(["P", "Q"]);
        var second = new CompilationTest("namespace Library; public record Value;", name: "OtherLibrary")
            .Run().EmitReference().WithAliases(["P", "R"]);
        var test = new CompilationTest("""
            extern alias Q;
            using Foam;
            [Step] public partial record Read { private Q::Library.Value Execute() => new(); }
            """);
        test.AddReference(reverse ? second : first);
        test.AddReference(reverse ? first : second);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var source = run.GetSource("Foam.Leaf.Read");
        Assert.Contains("extern alias Q;", source);
        Assert.DoesNotContain("extern alias P;", source);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_Should_UseTheOrdinalAlias_When_TheSameAssemblyIsReferencedTwice(bool reverse)
    {
        // arrange
        var library = new CompilationTest("namespace Library; public record Payload(int Value);", name: "Library").Run();
        var first = library.EmitReference().WithAliases(["P"]);
        var second = library.EmitReference().WithAliases(["Q"]);
        var test = new CompilationTest("""
            extern alias Q;
            using Foam;
            [Step] public partial record Leaf { private Q::Library.Payload Execute() => new(1); }
            """);
        test.AddReference(reverse ? second : first);
        test.AddReference(reverse ? first : second);
        test.Add("""
            using Foam;
            [Step] public partial record Read { private IStep<int> Execute() => Steps.Leaf().Map(p => p.Value); }
            """, "Read.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Contains("extern alias P;", run.GetSource("Foam.Leaf.Leaf"));
        Assert.Contains("extern alias P;", run.GetSource("Foam.PlanNodes.Read.0"));
    }

    [Fact]
    public void Generate_Should_LinkTheSharedPlan_When_TheCanonicalAliasIsOnADuplicateReference()
    {
        // arrange
        var library = new CompilationTest("""
            using Foam;
            namespace Remote;
            [Step] public partial record Read(int X) { private int Execute() => X; }
            [Step] public partial record Compose(int X) { private IStep<int> Execute() => Steps.Read(X).Map(x => x + 1); }
            """, name: "Imported").Run();
        var test = new CompilationTest("""
            extern alias Q;
            using Foam;
            [Step] public partial record Composition
            {
                private IStep<int> Execute() => Q::Remote.Steps.Compose(3).Map(x => x + 1);
            }
            """);
        test.AddReference(library.EmitReference().WithAliases(["P"]));
        test.AddReference(library.EmitReference().WithAliases(["Q"]));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Contains("static () => P::Remote.Compose.__FoamSharedPlan", run.GetSource("Foam.PlanNodes.Composition.0"));
    }

    [Fact]
    public void Generate_Should_PreserveABaseErrorIdentity_When_AnAliasedFailureIsRecovered()
    {
        // arrange
        var reference = new CompilationTest("namespace Library; public record BaseError; public record Specific : BaseError;", name: "Errors")
            .Run().EmitReference().WithAliases(["P", "Q"]);
        var test = new CompilationTest("""
            extern alias Q;
            using Foam;
            [Step] public partial record Read { private Result<int> Execute() => Flow.Error(new Q::Library.Specific()); }
            """, reference: reference);
        test.Add("""
            extern alias P;
            using Foam;
            [Step] public partial record Handle { private IStep<int> Execute() => Steps.Read().OrElse(failure => failure switch { P::Library.Specific => Flow.Ok(1), _ => failure }); }
            """, "Handle.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.DoesNotContain("P::Library.Specific", run.GetSource("Foam.Root.Handle"));
        var library = Assert.IsAssignableFrom<IAssemblySymbol>(run.Input.GetAssemblyOrModuleSymbol(reference));
        var error = ErrorTypeInfo.From(library.GetTypeByMetadataName("Library.Specific")!, run.Input);
        Assert.Equal("P::Library.Specific", error.Name);
        Assert.Contains("P::Library.BaseError", error.Bases);
    }

    [Theory]
    [InlineData("private")]
    [InlineData("internal")]
    public void Generate_Should_ReportAnInaccessibleType_When_APublicResultExposesANonPublicNestedType(string accessibility)
    {
        // arrange
        var source = $$"""
            using Foam;
            [Step] public partial record Read
            {
                {{accessibility}} sealed record Row;
                private Row Execute() => new();
            }
            """;

        // act
        var rejected = new CompilationTest(source).Run();
        var corrected = new CompilationTest(source.Replace($"{accessibility} sealed record", "public sealed record", StringComparison.Ordinal)).Run();

        // assert
        AssertSignatureRejection(rejected, "Row");
        Assert.Equal("Generated code cannot expose the inaccessible type 'global::Read.Row' used in 'Read'. "
            + "Make the type accessible to generated code: use a public type for a public step, or an internal type for an internal step. "
            + "See https://chillicream.com/docs/foam/diagnostics/foam222 or docs/diagnostics/foam222.md in the Foam package.",
            Assert.Single(rejected.GeneratorDiagnostics).GetMessage());
        corrected.AssertValid();
    }

    [Fact]
    public void Generate_Should_RejectAnAnonymousSlot_When_ThenReturnsAnOkValue()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            [Step] public partial record A(int X) { private int Execute() => X; }
            [Step] public partial record Read { private IStep<int> Execute() => Steps.A(1).Then(x => Flow.Ok(new { V = x })).Map(row => row.V); }
            """);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM222", issue.Id);
        Assert.Equal("new { V = x }", issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken).Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
    }

    [Theory]
    [InlineData("Steps.A(1)")]
    [InlineData("Steps.A(1).Map(x => x + 2)")]
    public void Generate_Should_ReportUnresolvedOk_When_AWrapperChildHasAnUnboundTuple(string source)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            [Step] public partial record A(int X) { private int Execute() => X; }
            [Step] public partial record Echo<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => {{source}}.Then(y => Steps.Echo(Flow.Ok((y, 1)))).Map(t => t.Item1);
            }
            """);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", issue.Id);
        Assert.Contains("cannot infer the value type of 'Flow.Ok'", issue.GetMessage());
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken).Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
    }

    [Theory]
    [InlineData("new[] { (y, new Payload::Library.Box()) }", "t.Length")]
    [InlineData("Helpers.Box((y, new Payload::Library.Box()))", "t.Value.Item2.Value")]
    [InlineData("Helpers.Optional((y, new Payload::Library.Box()))", "t.HasValue ? t.Value.Item2.Value : 0")]
    [InlineData("Helpers.List((y, new Payload::Library.Box()))", "t.Count")]
    public void Generate_Should_ReportUnresolvedOk_When_AWrapperChildContainsAnUnboundAliasedTuple(
        string value, string projection)
    {
        // arrange
        var test = new CompilationTest($$"""
            extern alias Payload;
            using System.Collections.Generic;
            using Foam;
            public sealed record Box<T>(T Value);
            public static class Helpers
            {
                public static Box<T> Box<T>(T value) => new(value);
                public static T? Optional<T>(T value) where T : struct => value;
                public static List<T> List<T>(T value) => new() { value };
            }
            [Step] public partial record A(int X) { private int Execute() => X; }
            [Step] public partial record Echo<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => Steps.A(1).Then(y => Steps.Echo(Flow.Ok({{value}}))).Map(t => {{projection}});
            }
            """, reference: PayloadReference());

        // act
        var run = test.Run();

        // assert
        Assert.Null(run.Result.Exception);
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", issue.Id);
        Assert.Contains("cannot infer the value type of 'Flow.Ok'", issue.GetMessage());
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken).Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
    }

    [Theory]
    [InlineData("Read", "(T Value, Payload::Library.Box Box)")]
    [InlineData("Other", null)]
    public void ReadInferredType_Should_UseOnlyInScopeTypeParameters_When_AWritableTupleIsRequired(
        string declaringType, string? expected)
    {
        // arrange
        var test = new CompilationTest("""
            extern alias Payload;
            public sealed class Read<T>
            {
                private (T Value, Payload::Library.Box Box) Execute() => default;
            }
            public sealed class Other<T>
            {
                private (T Value, Payload::Library.Box Box) Execute() => default;
            }
            """, reference: PayloadReference());
        var run = test.Run();
        var tree = Assert.Single(run.Input.SyntaxTrees);
        var token = TestContext.Current.CancellationToken;
        var model = run.Input.GetSemanticModel(tree);
        var methods = tree.GetRoot(token).DescendantNodes().OfType<MethodDeclarationSyntax>().ToArray();
        var execute = methods.Single(method => ((ClassDeclarationSyntax)method.Parent!).Identifier.ValueText == "Read");
        var declaration = methods.Single(method => ((ClassDeclarationSyntax)method.Parent!).Identifier.ValueText == declaringType);
        var type = model.GetTypeInfo(declaration.ReturnType, token).Type!;
        var computed = new ComputedPlanTypes(model, execute, token);

        // act
        var name = computed.ReadInferredType(type, execute.ExpressionBody!.Expression.SpanStart, out var rejection,
            requireWritableTuple: true);

        // assert
        Assert.Equal(expected, name);
        Assert.Null(rejection);
    }

    [Fact]
    public void Generate_Should_UseTheCompositionTypeParameter_When_AnOkTupleNeedsAnAlias()
    {
        // arrange
        var test = new CompilationTest("""
            extern alias Payload;
            using Foam;
            [Step] public partial record Read<T>(IStep<T> Child, T Value)
            {
                private IStep<T> Execute()
                    => Child.Then(y => Flow.Ok((Value, y, new Payload::Library.Box()))).Map(t => t.Item1);
            }
            """, reference: PayloadReference());

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Contains("(T Value, T y, Payload::Library.Box)", run.GetSource("Foam.PlanNodes.Read.1"));
    }

    [Fact]
    public void Generate_Should_NameTheTupleElements_When_ThenReturnsAnOkValue()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            [Step] public partial record A(int X) { private int Execute() => X; }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => Steps.A(3).Then(x => Flow.Ok((V: x, W: 1))).Map(row => row.V);
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Contains("(global::System.Int32 V, global::System.Int32 W)", run.GetSource("Foam.PlanNodes.Read.0"));
    }

    [Theory]
    [InlineData("private")]
    [InlineData("protected")]
    [InlineData("private protected")]
    [InlineData("internal")]
    public void Generate_Should_RejectTheLeaf_When_ItsNestedErrorIsLessVisible(string accessibility)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            [Step] public partial record Read(int X)
            {
                {{accessibility}} sealed record Oops(int Id);
                private Result<int> Execute() => X > 5 ? Error(new Oops(X)) : Ok(X);
            }
            """);

        // act
        var run = test.Run();

        // assert
        AssertSignatureRejection(run, "Error(new Oops(X))");
        Assert.Equal(
            "Generated code cannot expose the inaccessible type 'global::Read.Oops' used in 'Read'. "
                + "Make the type accessible to generated code: use a public type for a public step, or an internal type for an internal step. "
                + "See https://chillicream.com/docs/foam/diagnostics/foam222 or docs/diagnostics/foam222.md in the Foam package.",
            Assert.Single(run.GeneratorDiagnostics).GetMessage());
    }

    [Theory]
    [InlineData("public", "Types.Oops", false)]
    [InlineData("public", "Envelope<Types.Oops[]>.Case<int>", false)]
    [InlineData("public", "Envelope<int>.Case<Types.Oops[]>", false)]
    [InlineData("public", "Types.Oops[]", false)]
    [InlineData("public", "Types.Code?[]", false)]
    [InlineData("internal", "Envelope<Types.Oops[]>.Case<int>", true)]
    [InlineData("internal", "Types.Oops", true)]
    public void Generate_Should_CheckEffectiveErrorVisibility(string visibility, string errorType, bool valid)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            internal static class Types { public sealed record Oops; public enum Code { Failed } }
            public class Envelope<T> { public sealed record Case<U>; }
            [Step] {{visibility}} partial record Read
            {
                private Result<int> Execute() => Error<{{errorType}}>(default!);
            }
            """);

        // act
        var run = test.Run();

        // assert
        if (valid)
        {
            run.AssertValid();
            Assert.NotNull(run.Output.GetTypeByMetadataName("Read+Error"));
        }
        else
        {
            AssertSignatureRejection(run, $"Error<{errorType}>(default!)");
        }
    }

    [Theory]
    [InlineData("private")]
    [InlineData("protected")]
    [InlineData("private protected")]
    public void Generate_Should_RejectTheLeaf_When_ACompositionCallsIt(string accessibility)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static Steps;
            [Step] public partial record Read(int X)
            {
                {{accessibility}} sealed record Oops(int Id);
                private Result<int> Execute() => X > 5 ? Error(new Oops(X)) : Ok(X);
            }
            [Step] public partial record Compose { private IStep<int> Execute() => Read(3).Map(x => x + 1); }
            """);

        // act
        var run = test.Run();

        // assert
        AssertSignatureRejection(run, "Error(new Oops(X))");
        Assert.Contains(
            "inaccessible type 'global::Read.Oops' used in 'Read'",
            Assert.Single(run.GeneratorDiagnostics).GetMessage());
    }

    [Fact]
    public void Generate_Should_RejectTheLeaf_When_ADerivedCallerCanNameItsProtectedError()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            using static Steps;
            public abstract record Scope { protected sealed record Oops(int Id); }
            [Step] public partial record Read(int X) : Scope
            {
                private Result<int> Execute() => X > 5 ? Error(new Oops(X)) : Ok(X);
            }
            [Step] public partial record Compose : Scope
            {
                private IStep<int> Execute() => Read(7).Map(x => x + 1);
            }
            """);

        // act
        var run = test.Run();

        // assert
        AssertSignatureRejection(run, "Error(new Oops(X))");
        Assert.Contains(
            "inaccessible type 'global::Scope.Oops' used in 'Read'",
            Assert.Single(run.GeneratorDiagnostics).GetMessage());
    }

    [Theory]
    [InlineData("new Oops(X)", "Error(new Oops(X))", false)]
    [InlineData("new Oops(X)", "Error(new Oops(X))", true)]
    [InlineData("new Envelope<Oops>()", "Error(new Envelope<Oops>())", false)]
    [InlineData("new Envelope<Oops>()", "Error(new Envelope<Oops>())", true)]
    public void Generate_Should_CheckProtectedInternalErrorsAgainstTheDeclaringAssembly(
        string error,
        string site,
        bool friend)
    {
        // arrange
        var producer = new CompilationTest(
            $$"""
            using System.Runtime.CompilerServices;
            {{(friend ? "[assembly: InternalsVisibleTo(\"App\")]" : "")}}
            namespace Library;

            public class Envelope<T>;
            public abstract record Base { protected internal sealed record Oops(int Id); }
            """,
            "Library").Run();
        var test = new CompilationTest(
            $$"""
            using Foam;
            using Library;
            using static Foam.Flow;
            using static Steps;
            [Step] internal partial record Load(int X) : Base
            {
                private Result<int> Execute() => X > 5 ? Error({{error}}) : Ok(X);
            }
            """,
            "App",
            producer.EmitReference());

        // act
        var run = test.Run();

        // assert
        if (friend)
        {
            run.AssertValid();
            Assert.Empty(run.GeneratorDiagnostics);
            Assert.NotNull(run.Output.GetTypeByMetadataName("Load+Error"));
        }
        else
        {
            AssertSignatureRejection(run, site);
            Assert.Contains("inaccessible type", Assert.Single(run.GeneratorDiagnostics).GetMessage());
        }
    }

    [Fact]
    public void Generate_Should_NotEmitInaccessibleErrors_When_ACompositionCallsAForeignProtectedInternalLeaf()
    {
        // arrange
        var producer = new CompilationTest(
            """
            namespace Library;

            public abstract record Base { protected internal sealed record Oops(int Id); }
            """,
            "Library").Run();
        var test = new CompilationTest(
            """
            using Foam;
            using Library;
            using static Foam.Flow;
            using static Steps;
            [Step] internal partial record Load(int X) : Base
            {
                private Result<int> Execute() => X > 5 ? Error(new Oops(X)) : Ok(X);
            }
            [Step] internal partial record Read(int X) { private IStep<int> Execute() => Load(X); }
            """,
            "App",
            producer.EmitReference());

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Equal("FOAM222", Assert.Single(run.GeneratorDiagnostics).Id);
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static diagnostic => diagnostic.Id == "CS0122");
    }

    [Theory]
    [InlineData("Load(X)", "Load(X)", null)]
    [InlineData("Load(X).OrElse(error => error)", "Load(X)", null)]
    [InlineData("Load(0).OrElse(_ => Load(X))", "Load(X)", null)]
    [InlineData("Load(X).OrElse(_ => Ok(0))", null, null)]
    [InlineData("Load(X).MapError(_ => new PublicError())", null, "global::PublicError")]
    [InlineData("Load(X).MapError(_ => new InternalError())", "new InternalError()", null)]
    public void Generate_Should_CheckOnlyErrorsThatEscapeAComposition(
        string expression,
        string? site,
        string? errorCase)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static Steps;
            internal sealed record InternalError;
            public sealed record PublicError;
            [Step] internal partial record Load(int X)
            {
                private Result<int> Execute() => X > 5 ? Error(new InternalError()) : Ok(X);
            }
            [Step] public partial record Read(int X)
            {
                private IStep<int> Execute() => {{expression}};
            }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Contains("typeof(global::InternalError)", run.GetSource("Foam.Leaf.Load"));
        if (site is not null)
        {
            var issue = Assert.Single(run.GeneratorDiagnostics);
            Assert.Equal("FOAM222", issue.Id);
            Assert.Equal(
                site,
                run.Input.SyntaxTrees.Single()
                    .GetText(TestContext.Current.CancellationToken)
                    .ToString(issue.Location.SourceSpan));
            Assert.Contains("inaccessible type 'global::InternalError' used in 'Read'", issue.GetMessage());
            var step = run.Output.GetTypeByMetadataName("Read")!;
            Assert.Empty(step.GetTypeMembers("Error"));
            Assert.DoesNotContain(
                step.GetAttributes(),
                attribute => attribute.AttributeClass?.Name == "StepContractAttribute");
        }
        else
        {
            run.AssertValid();
            var generated = run.GetSource("Foam.Root.Read");
            Assert.DoesNotContain("typeof(global::InternalError)", generated);
            if (errorCase is not null)
            {
                Assert.Contains($"typeof({errorCase})", generated);
            }
            else
            {
                Assert.Null(run.Output.GetTypeByMetadataName("Read+Error"));
            }
        }
    }

    [Fact]
    public void Generate_Should_CaptureAliasedChildren_When_AnImportedWrapperTakesTwoSteps()
    {
        // arrange
        var wrapper = new CompilationTest("""
            using System.Threading.Tasks;
            using Foam;
            namespace Wrappers;
            [StepContract([])]
            public sealed record Pair<T>(IStep<T> Body, IStep<T> Other) : IStep<T>
            {
                private static readonly Plan<Pair<T>, T> s_plan = new(
                    PlanNode.LeafAsync<Pair<T>, T>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<T> IStep<T>.Plan => s_plan;

                private ValueTask<Result<T>> Execute(StepContext context) => Body.RunAsync(context);
            }
            public static class Steps
            {
                [StepFactory] public static Pair<T> Pair<T>(IStep<T> body, IStep<T> other) => new(body, other);
            }
            """, name: "Wrappers").Run().EmitReference();
        var test = new CompilationTest("""
            extern alias Payload;
            using Foam;
            [Step] public partial record Read { private Payload::Library.Box Execute() => new(); }
            """, reference: PayloadReference());
        test.AddReference(wrapper);
        test.Add("""
            using Foam;
            [Step] public partial record Compose
            {
                private IStep<int> Execute() => Wrappers.Steps.Pair(Steps.Read(), Steps.Read()).Map(box => box.Value);
            }
            """, "Compose.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Contains("extern alias Payload;", run.GetSource("Foam.PlanNodes.Compose.0"));
    }

    private static MetadataReference PayloadReference()
        => new CompilationTest("namespace Library; public record Box { public int Value => 1; public static Box Create() => new(); }", name: "Payload")
            .Run().EmitReference().WithAliases(["Payload"]);
}
