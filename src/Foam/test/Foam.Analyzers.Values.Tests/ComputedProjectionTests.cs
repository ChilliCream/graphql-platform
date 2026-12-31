using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Emit;

namespace Foam.Analyzers.Tests;

public class ComputedProjectionTests
{
    private const string Leaves = """
        using Foam;
        public static partial class S
        {
            [Step] public partial record Number(int Value) { private int Execute() => Value; }
            [Step] public partial record Length(string Text) { private int Execute() => Text.Length; }
        }
        """;

    private const string LegacyLeaves = """
        using Foam;
        [Step] public partial record Number(int Value) { private int Execute() => Value; }
        [Step] public partial record Length(string Text) { private int Execute() => Text.Length; }
        """;

    private const string NotNullStep = """
        public static partial class S
        {
            [Step] public partial record ValNN<T>(T Value) where T : notnull { private T Execute() => Value; }
        }
        """;

    private const string EchoStep = """
        public static partial class S
        {
            [Step] public partial record Echo<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
        }
        """;

    [Theory]
    [InlineData("from x in S.Number(3) let s = MaybeNull(x) from z in S.Length(s ?? \"none\") select z")]
    [InlineData(
        "from x in S.Number(3) let s = x > 5 ? \"large\" : null from z in S.Length(s ?? \"none\") select z")]
    [InlineData("S.Number(3).Map(x => MaybeNull(x)).Then(s => S.Length(s ?? \"none\"))")]
    [InlineData("S.Number(3).Map<int, string?>(x => MaybeNull(x)).Then(s => S.Length(s ?? \"none\"))")]
    [InlineData("S.Number(3).Map(x => (N: x, Text: MaybeNull(x))).Then(t => S.Length(t.Text ?? \"none\"))")]
    [InlineData("S.Number(3).Map(x => new[] { MaybeNull(x) }).Then(a => S.Length(a[0] ?? \"none\"))")]
    [InlineData(
        "S.Number(3).Map(x => new Box<string?[]>([MaybeNull(x)])).Then(b => S.Length(b.Value[0] ?? \"none\"))")]
    [InlineData("(from x in S.Number(3) select MaybeNull(x)).Then(s => S.Length(s ?? \"none\"))")]
    public async Task Generate_Should_KeepNullability_When_AValueIsComputed(string body)
    {
        // arrange
        var test = CreateTest(body);

        // act
        var run = test.Run();
        var value = await RunAsync(run);

        // assert
        Assert.Equal(4, value);
    }

    [Theory]
    [InlineData("S.Number(3).Map(x => MaybeNull(x))")]
    [InlineData("from x in S.Number(3) select MaybeNull(x)")]
    public void Generate_Should_UseTheDeclaredResultType_When_TheProjectionIsTerminal(string body)
    {
        // arrange
        var test = CreateTest(body, resultType: "string?");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        run.EmitReference();
    }

    [Theory]
    [InlineData("from x in S.Number(9) let t = (N: x, S: MaybeNull(x)) from z in S.Length(t.S ?? \"\") select z", "int")]
    [InlineData("(from x in S.Number(9) select (N: x, S: MaybeNull(x))).Then(t => S.Length(t.S ?? \"\"))", "int")]
    [InlineData("from x in S.Number(9) let s = Identity(MaybeNull(x)) from n in S.Length(s) select n", "int")]
    [InlineData("(from x in S.Number(9) select x switch { 1 => null, _ => \"large\" }).Then(s => S.Length(s))", "int")]
    [InlineData("from x in S.Number(9) let s = (string?)MaybeNull(x) from n in S.Length(s) select n", "int")]
    [InlineData("(from x in S.Number(9) select Wrap(MaybeNull(x)).Value).Then(s => S.Length(s))", "int")]
    [InlineData("from x in S.Number(9) let s = ReadBox(x).Value from n in S.Length(s) select n", "int")]
    [InlineData("(from x in S.Number(9) select ReadList(x)[0]).Then(s => S.Length(s))", "int")]
    [InlineData("(from x in S.Number(9) select MaybeNull(x)).Then(s => S.Length(s))", "int")]
    [InlineData("from x in S.Number(9) let s = MaybeNull(x) from n in S.Length(s) select n", "int")]
    [InlineData("(from x in S.Number(9) select MaybeNull(x)).Map(s => s.Length)", "int")]
    [InlineData("S.Echo(from x in S.Number(9) select MaybeNull(x))", "string")]
    [InlineData("(from x in S.Number(9) let s = MaybeNull(x) select s).Map(s => s.Length)", "int")]
    [InlineData("(from x in S.Number(9) select MaybeNull(x)).Do(s => S.Length(s)).Map(s => 1)", "int")]
    [InlineData("from x in S.Number(3) let s = MaybeNull(x) select s?.Trim()", "string")]
    public void Generate_Should_NotIntroduceNullableWarnings_When_AQueryProjectsANullableValue(string body, string resultType)
    {
        // arrange
        var test = CreateTest(body, EchoStep,
            resultType: resultType);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        run.EmitReference();
    }

    [Theory]
    [InlineData("S.Number(3).Map(x => MaybeNull(x))")]
    [InlineData("S.Number(3).Map(x => MaybeNull(x)).Then(s => Flow.Ok(s))")]
    [InlineData("S.Number(3).Map(x => MaybeNull(x)).Then(s => Flow.Ok(s?.Trim()))")]
    [InlineData("S.Number(3).Map(x => MaybeNull(x)).Then(s => Flow.Ok(s ?? MaybeNull(1)))")]
    [InlineData("S.Number(3).Map(x => MaybeNull(x)).Then(s => Flow.Ok(Identity(s)))")]
    [InlineData("S.Number(3).Map(x => { return MaybeNull(x); }).Then(s => Flow.Ok(s))")]
    [InlineData("S.Number(3).Map(x => { return MaybeNull(x); })")]
    [InlineData("S.Number(3).Map(x => { return x > 100 ? \"a\" : null; })")]
    public void Generate_Should_KeepOnlyTheAuthoredWarning_When_ExecuteNarrowsAMapResult(string body)
    {
        // arrange
        var test = CreateTest(body, resultType: "string");
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Default));

        // act
        var run = test.Run();

        // assert
        var warning = Assert.Single(run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);
        Assert.Equal("CS8619", warning.Id);
        Assert.True(run.Input.ContainsSyntaxTree(warning.Location.SourceTree));
    }

    [Theory]
    [InlineData("Flow.Ok<Item>(new(1))", "Item")]
    [InlineData("Flow.Ok<System.Collections.Generic.List<int>>([1])", "System.Collections.Generic.List<int>")]
    [InlineData("Flow.Ok<System.Func<int>>(() => 1)", "System.Func<int>")]
    [InlineData("Flow.Ok<System.Func<int>>(ReadNumber)", "System.Func<int>")]
    [InlineData("Flow.Ok<Item>(Offset > 0 ? new(1) : new(2))", "Item")]
    [InlineData("Flow.Ok<string>(default)", "string", "CS8625")]
    [InlineData("Flow.Ok<string>(null)", "string", "CS8625")]
    public void Generate_Should_PreserveTargetTyping_When_AnOkResultIsTerminal(
        string body, string resultType, string? expectedWarning = null)
    {
        // arrange
        var test = CreateTest(body, "public sealed record Item(int Value);", resultType: resultType);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Default));

        // act
        var run = test.Run();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var diagnostics = run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);
        if (expectedWarning is null)
        {
            Assert.Empty(diagnostics);
        }
        else
        {
            var warning = Assert.Single(diagnostics);
            Assert.Equal(expectedWarning, warning.Id);
            Assert.True(run.Input.ContainsSyntaxTree(warning.Location.SourceTree));
        }
        Assert.True(run.Output.Emit(Stream.Null, cancellationToken: TestContext.Current.CancellationToken).Success);
    }

    [Fact]
    public void Generate_Should_NotThrow_When_AMapSlotTypeTextDoesNotParse()
    {
        // arrange
        var test = CreateTest("(from x in S.Number(3) let t = (x, x + 1) select t).Map(t => t.Item1 + t.Item2)");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Null(run.Result.Exception);
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Contains(run.Result.GeneratedSources, source => source.HintName == "Foam.PlanNodes.Composition.0.g.cs");
    }

    [Fact]
    public void Generate_Should_KeepTheNeighbourPlan_When_AMapSlotTypeTextDoesNotParse()
    {
        // arrange
        var test = CreateTest("S.Number(3).Map(x => x + 1).Then(y => S.Number(y))");
        test.Add("""
            using Foam;
            public static partial class S
            {
                [Step] public partial record Broken(int Value)
                {
                    private IStep<int> Execute() =>
                        (from x in S.Number(Value) let t = (x, x + 1) select t).Map(t => t.Item1 + t.Item2);
                }
            }
            """, "Broken.cs");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var plan = Assert.Single(run.Result.GeneratedSources, source => source.HintName == "Foam.PlanNodes.Composition.0.g.cs");
        var diagnostics = run.Output.GetDiagnostics(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error
            && diagnostic.Location.SourceTree == plan.SyntaxTree);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Id == "CS0103"
            && diagnostic.GetMessage().Contains("'Steps'", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(NullableContextOptions.Warnings,
        "(N: x, S: H.MaybeNull(x))", "t", "t.S ?? \"\"",
        "(global::System.Int32 N, global::System.String S)")]
    [InlineData(NullableContextOptions.Warnings,
        "System.Collections.Generic.KeyValuePair.Create(x, x > 5 ? \"a\" : null)", "p", "p.Value ?? \"\"",
        "global::System.Collections.Generic.KeyValuePair<global::System.Int32, global::System.String>")]
    [InlineData(NullableContextOptions.Annotations,
        "new System.Func<string?>(() => H.MaybeNull(x))", "f", "f() ?? \"\"",
        "global::System.Func<global::System.String>")]
    public void Generate_Should_KeepTheUnannotatedSlot_When_OnlyOneNullableOptionIsEnabled(
        NullableContextOptions nullable, string projection, string slot, string argument, string slotType)
    {
        // arrange
        var test = CreateTest($"S.Number(3).Map(x => {projection}).Then({slot} => S.Length({argument}))",
            nullable: nullable);
        test.Add("""
            #nullable enable annotations
            public static class H
            {
                public static string? MaybeNull(int value) => value > 5 ? "large" : null;
            }
            """, "Helper.cs");
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Default));

        // act
        var run = test.Run();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Contains($"ParameterNode<{slotType}> Variable_{slot} =", run.GetSource("Foam.PlanNodes.Composition.0"),
            StringComparison.Ordinal);
        Assert.DoesNotContain(run.Output.GetDiagnostics(TestContext.Current.CancellationToken), diagnostic =>
            diagnostic.Severity >= DiagnosticSeverity.Warning
            && diagnostic.Location.SourceTree is { } tree && !run.Input.ContainsSyntaxTree(tree));
    }

    [Fact]
    public async Task Generate_Should_NotAddNullableWarnings_When_AGenericWrapperComposesAMappedChild()
    {
        // arrange
        var test = CreateTest("S.G(S.Number(3))", """
            public static partial class S
            {
                [Step] public partial record Echo<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child;
                }
                [Step] public partial record G<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child.Map(x => H.Id(x)).Then(y => S.Echo(Flow.Ok(y)));
                }
            }
            public static class H
            {
                public static T Id<T>(T value) => value;
            }
            """);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Default));

        // act
        var run = test.Run();
        var diagnostics = run.Output.GetDiagnostics(TestContext.Current.CancellationToken);
        var value = await RunAsync(run, static assembly =>
        {
            var number = Activator.CreateInstance(assembly.GetType("S+Number", throwOnError: true)!, 3)!;
            var wrapper = assembly.GetType("S+G`1", throwOnError: true)!.MakeGenericType(typeof(int));
            return (IStep<int>)Activator.CreateInstance(wrapper, number)!;
        });

        // assert
        Assert.Empty(diagnostics.Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        Assert.Contains("global::S.Echo<T>", run.GetSource("Foam.PlanNodes.S.G.1"));
        Assert.Equal(3, value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_KeepTheNullableResult_When_AWrapperForwardsAnExplicitOk(bool acceptsNull)
    {
        // arrange
        var parameter = acceptsNull ? "string?" : "string";
        var test = CreateTest("S.Number(3).Then(x => S.Echo(Flow.Ok<string?>(\"v\" + x))).Then(s => S.Size(s))",
            $$"""
            public static partial class S
            {
                [Step] public partial record Echo<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
                [Step] public partial record Size({{parameter}} Value) { private int Execute() => Value?.Length ?? -1; }
            }
            """);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Default));

        // act
        var run = test.Run();

        // assert
        var warnings = run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning).ToArray();
        if (acceptsNull)
        {
            Assert.Empty(warnings);
        }
        else
        {
            var warning = Assert.Single(warnings, diagnostic => run.Input.ContainsSyntaxTree(diagnostic.Location.SourceTree));
            Assert.Equal("CS8604", warning.Id);
            Assert.All(warnings, diagnostic =>
            {
                Assert.Equal(warning.Id, diagnostic.Id);
                Assert.Equal(warning.Location.GetMappedLineSpan().Path, diagnostic.Location.GetMappedLineSpan().Path);
                Assert.Equal(warning.Location.GetMappedLineSpan().StartLinePosition.Line,
                    diagnostic.Location.GetMappedLineSpan().StartLinePosition.Line);
            });
        }

        Assert.Equal(2, await RunAsync(run, assertValid: acceptsNull));
    }

    [Theory]
    [InlineData("S.Echo<string>", "string")]
    [InlineData("new S.Echo<string>", "string")]
    [InlineData("S.Echo<string?>", "string?")]
    public async Task Generate_Should_KeepTheWrapperType_When_TheWrapperHasAnExplicitTypeArgument(
        string wrapper, string parameter)
    {
        // arrange
        var test = CreateTest($"S.Number(3).Then(x => {wrapper}(Flow.Ok<string?>(\"v\" + x))).Then(s => S.Size(s))",
            $$"""
            public static partial class S
            {
                [Step] public partial record Echo<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
                [Step] public partial record Size({{parameter}} Value) { private int Execute() => Value?.Length ?? -1; }
            }
            """);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Default));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(2, await RunAsync(run));
    }

    [Fact]
    public async Task Generate_Should_KeepTheNullableValueType_When_AWrapperForwardsAnExplicitOk()
    {
        // arrange
        var test = CreateTest("S.Number(3).Then(x => S.Echo(Flow.Ok<int?>(x))).Then(x => S.Size(x))",
            """
            public static partial class S
            {
                [Step] public partial record Echo<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
                [Step] public partial record Size(int? Value) { private int Execute() => Value ?? -1; }
            }
            """);

        // act
        var result = await RunAsync(test.Run());

        // assert
        Assert.Equal(3, result);
    }

    [Theory]
    [InlineData("S.Echo(S.Number(3).Map(x => MaybeNull(x)))")]
    [InlineData("S.Number(3).Then(x => S.Val<string?>(MaybeNull(x)))")]
    public void Generate_Should_KeepOnlyTheAuthoredWarning_When_ANullableCallEndsANonNullPlan(string body)
    {
        // arrange
        var test = CreateTest(body, """
            public static partial class S
            {
                [Step] public partial record Echo<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
                [Step] public partial record Val<T>(T Value) { private T Execute() => Value; }
            }
            """, resultType: "string");
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Default));

        // act
        var run = test.Run();

        // assert
        var warning = Assert.Single(run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);
        Assert.Equal("CS8619", warning.Id);
        Assert.True(run.Input.ContainsSyntaxTree(warning.Location.SourceTree));
    }

    [Theory]
    [InlineData("S.Number(3).Map(x => Values.Who(x)!.Value)", "string")]
    [InlineData("S.Number(3).Map(x => ReadList(x)[0])", "string")]
    [InlineData("S.Number(3).Map(x => (N: x, S: MaybeNull(x)).S)", "string")]
    [InlineData("S.Number(3).Map(x => (N: x, S: MaybeNull(x)))", "(int N, string S)")]
    public void Generate_Should_KeepOnlyTheAuthoredWarning_When_ATerminalMapReturnsANullableValue(
        string body, string resultType)
    {
        // arrange
        var test = CreateTest(body, "public static class Values { public static Box<string?>? Who(int value) => new Box<string?>(null); }", resultType: resultType);
        var tree = test.Compilation.SyntaxTrees.Single();
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Default));

        // act
        var run = test.Run();

        // assert
        var warning = Assert.Single(run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);
        Assert.Equal("CS8619", warning.Id);
        Assert.Same(tree, warning.Location.SourceTree);
    }

    [Fact]
    public async Task Generate_Should_AllowAMemberRead_When_AReferenceSlotIsCopied()
    {
        // arrange
        var test = CreateTest("S.Number(9).Map(x => MaybeNull(x)!).Then(s => S.Number(s.Length + s.Length))");

        // act
        var result = await RunAsync(test.Run());

        // assert
        Assert.Equal(10, result);
    }

    [Fact]
    public void Generate_Should_MapTheAuthoredColumn_When_AResultHelperHasABoundary()
    {
        // arrange
        var test = CreateTest("S.Number(3).Then(x => Flow.Ok(MaybeNull(x).Trim()))", resultType: "string");
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Default));

        // act
        var run = test.Run();
        var warnings = run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Id == "CS8602").ToArray();

        // assert
        var authored = Assert.Single(warnings, diagnostic => run.Input.ContainsSyntaxTree(diagnostic.Location.SourceTree));
        var copied = Assert.Single(warnings, diagnostic => !run.Input.ContainsSyntaxTree(diagnostic.Location.SourceTree));
        var expected = authored.Location.GetMappedLineSpan();
        var actual = copied.Location.GetMappedLineSpan();
        Assert.Equal(expected.Path, actual.Path);
        Assert.Equal(expected.Span, actual.Span);
    }

    [Theory]
    [InlineData("S.Number(3).Then(x => S.Length(MaybeNull(x).Trim()))")]
    [InlineData("S.Number(3).Map(x => {\n        return MaybeNull(x).Length;\n    })")]
    [InlineData("from x in S.Number(3) let n = MaybeNull(x).Length select n + 1")]
    [InlineData("from x in S.Number(3) select MaybeNull(x).Length")]
    [InlineData("S.Number(3).Then(x => MaybeNull(x).Length != 0 ? Flow.Ok(1) : Flow.Ok(0))")]
    [InlineData("S.Fallible().OrElse(_ => Flow.Ok(MaybeNull(3).Length))")]
    [InlineData("S.Number(3).Then(x => S.Mark(MaybeNull(x).Length, Flow.Ok(x), 0))")]
    [InlineData("S.Number(3).Then(x => S.Mark(0, Flow.Ok(x), MaybeNull(x).Length))")]
    [InlineData("S.Number(3).Then(x => x switch { 0 => Flow.Ok(x), _ when MaybeNull(x).Length > 0 => Flow.Ok(1), _ => Flow.Ok(0) })")]
    [InlineData("S.Fallible().MapError(f => f switch { Missing => new Missing(), _ when MaybeNull(3).Length > 0 => new Missing(), _ => f })")]
    public void Generate_Should_MapTheAuthoredSpan_When_AHelperCopiesANullableDereference(string body)
    {
        // arrange
        var test = CreateTest(body, """
            public record Missing;
            public static partial class S
            {
                [Step] public partial record Fallible { private Result<int> Execute() => Flow.Error(new Missing()); }
                [Step] public partial record Mark(int First, IStep<int> Child, int Last)
                {
                    private IStep<int> Execute() => Child;
                }
            }
            """);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Default));

        // act
        var run = test.Run();
        var warnings = run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Id == "CS8602").ToArray();

        // assert
        var authored = Assert.Single(warnings, diagnostic => run.Input.ContainsSyntaxTree(diagnostic.Location.SourceTree));
        var copied = Assert.Single(warnings, diagnostic => !run.Input.ContainsSyntaxTree(diagnostic.Location.SourceTree));
        Assert.Equal(authored.Location.GetMappedLineSpan().Path, copied.Location.GetMappedLineSpan().Path);
        Assert.Equal(authored.Location.GetMappedLineSpan().Span, copied.Location.GetMappedLineSpan().Span);
    }

    [Theory]
    [InlineData("enable", NullableContextOptions.Annotations, 2)]
    [InlineData("disable", NullableContextOptions.Enable, 0)]
    public void Generate_Should_FollowTheAuthoredWarningsContext_When_ItDiffersFromTheProject(
        string setting, NullableContextOptions project, int expected)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            [Step] public partial record Composition
            {
                #nullable {{setting}} warnings
                private IStep<int> Execute() => Flow.Ok(Read().Length);
                private static string? Read() => null;
            }
            """);
        test.SetOptions(test.Compilation.Options.WithNullableContextOptions(project));

        // act
        var run = test.Run();
        var warnings = run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Id == "CS8602").ToArray();

        // assert
        Assert.Equal(expected, warnings.Length);
        if (expected != 0)
        {
            var authored = Assert.Single(warnings, diagnostic => run.Input.ContainsSyntaxTree(diagnostic.Location.SourceTree));
            var copied = Assert.Single(warnings, diagnostic => !run.Input.ContainsSyntaxTree(diagnostic.Location.SourceTree));
            var authoredSpan = authored.Location.GetMappedLineSpan();
            var copiedSpan = copied.Location.GetMappedLineSpan();
            Assert.Equal(authoredSpan.Path, copiedSpan.Path);
            Assert.Equal(authoredSpan.Span, copiedSpan.Span);
        }
    }

    [Fact]
    public void Generate_Should_KeepTheMappedConstraintWarning_When_AFactoryTypeViolatesNotNull()
    {
        // arrange
        var test = CreateTest("S.ValNN<string?>(MaybeNull(3))", NotNullStep, resultType: "string?");
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Default));

        // act
        var run = test.Run();

        // assert
        AssertOnlyMappedConstraintWarning(run);
    }

    [Fact]
    public void Generate_Should_KeepLaterHelperDeclarationsQuiet_When_TheFirstCopyEnablesWarnings()
    {
        // arrange
        var test = CreateTest("S.Number(3).Then(x => S.ValNN<string?>(MaybeNull(x)))",
            NotNullStep, resultType: "string?");
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Default));

        // act
        var run = test.Run();

        // assert
        AssertOnlyMappedConstraintWarning(run);
    }

    [Fact]
    public async Task Generate_Should_CloseTheContinuationSlot_When_AWrapperTakesAnExplicitFactory()
    {
        // arrange
        var test = CreateTest("S.G8(S.Val<string>(\"four\")).Then(s => S.Length(s))", """
            public static partial class S
            {
                [Step] public partial record Val<T>(T Value) { private T Execute() => Value; }
                [Step] public partial record Echo<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
                [Step] public partial record G8<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child.Map(x => Identity(x)).Then(y => S.Echo(Flow.Ok(y)));
                    private static T Identity(T value) => value;
                }
            }
            """);

        // act
        var result = await RunAsync(test.Run());

        // assert
        Assert.Equal(4, result);
    }

    [Fact]
    public void Generate_Should_KeepAnExplicitOkSlotOblivious_When_AnnotationsAreDisabled()
    {
        // arrange
        var test = CreateTest("S.Number(3).Then(x => Flow.Ok<string?>(\"s\" + x)).Then(s => S.Length(s))",
            nullable: NullableContextOptions.Disable);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Default));

        // act
        var run = test.Run();

        // assert
        Assert.Contains("ParameterNode<global::System.String> Variable_s", run.GetSource("Foam.PlanNodes.Composition.0"));
        Assert.DoesNotContain(run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning
                && diagnostic.Location.SourceTree is { } tree && !run.Input.ContainsSyntaxTree(tree));
    }

    [Fact]
    public async Task Generate_Should_KeepTheNullableChildType_When_AFactoryConstructsAGenericStep()
    {
        // arrange
        var test = CreateTest("S.G8(S.Val<string?>(MaybeNull(1)))",
            """
            public static partial class S
            {
                [Step] public partial record Val<T>(T Value) { private T Execute() => Value; }
                [Step] public partial record Echo<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
                [Step] public partial record G8<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child.Map(x => Id(x)).Then(y => S.Echo(Flow.Ok(y)));
                    private static T Id(T value) => value;
                }
            }
            """, resultType: "string?");

        // act
        var result = await RunAsync<string?>(test.Run(),
            assembly => (IStep<string?>)Activator.CreateInstance(assembly.GetType("Composition", throwOnError: true)!, 4)!);

        // assert
        Assert.Null(result);
    }

    [Fact]
    public void Generate_Should_KeepTheAuthoredReturnWarning_When_AMapBlockHasAnExplicitResultType()
    {
        // arrange
        var test = CreateTest("S.Number(3).Map<int, string>(x => { return MaybeNull(x); })", resultType: "string");
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Default));

        // act
        var run = test.Run();

        // assert
        var warning = Assert.Single(run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            diagnostic => diagnostic.Id == "CS8603" && run.Input.ContainsSyntaxTree(diagnostic.Location.SourceTree));
        Assert.Equal("MaybeNull(x)", warning.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(warning.Location.SourceSpan));
    }

    [Fact]
    public async Task Generate_Should_PreserveANullableTuple_When_AQueryReadsIt()
    {
        // arrange
        var test = CreateTest(
            "from x in S.Number(3) let t = TupleReader.Read(x) select t?.N ?? 17",
            "public static class TupleReader { public static (int N, string S)? Read(int x) => x > 5 ? (x, \"ok\") : null; }");

        // act
        var value = await RunAsync(test.Run());

        // assert
        Assert.Equal(17, value);
    }

    [Fact]
    public void Generate_Should_TypeThePatternVariable_When_TheTestedValueIsDynamic()
    {
        // arrange
        var test = CreateTest(
            "Source.Read() is var value ? S.Number((int)value) : S.Number(1)",
            "public static class Source { public static dynamic Read() => 7; }");
        test.AddReference(
            MetadataReference.CreateFromFile(
                typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location));
        test.AddReference(
            MetadataReference.CreateFromFile(typeof(Microsoft.CSharp.RuntimeBinder.Binder).Assembly.Location));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Contains(run.Result.GeneratedSources, source => source.HintName == "Foam.PlanNodes.Composition.0.g.cs");
    }

    [Fact]
    public void Generate_Should_NotInferAType_When_AMapResultIsTerminal()
    {
        // arrange
        var test = CreateTest("Flow.Ok(3).Map(x => MaybeNull(x))", resultType: "string?");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var semantics = Assert.Single(run.Result.TrackedSteps.Values.SelectMany(steps => steps)
            .SelectMany(step => step.Outputs)
            .Select(output => output.Value)
            .OfType<ValueTuple<RecordGenerationInfo, PlanNodeSemanticsInfo>>()
            .Where(entry => entry.Item1.Contract.Identity.DisplayName == "Composition")
            .Distinct()).Item2;
        Assert.Empty(semantics.ComputedTypes);
    }

    [Fact]
    public async Task Generate_Should_KeepTheSlotOblivious_When_NullableAnnotationsAreDisabled()
    {
        // arrange
        var test = CreateTest(
            "S.Number(3).Map(x => x > 5 ? \"large\" : null).Then(s => S.Length(s ?? \"none\"))",
            nullable: NullableContextOptions.Disable);

        // act
        var run = test.Run();
        var value = await RunAsync(run);

        // assert
        Assert.Equal(4, value);
        Assert.Contains(
            "ParameterNode<global::System.String> Variable_s",
            run.GetSource("Foam.PlanNodes.Composition.0"));
    }

    [Theory]
    [InlineData("S.Number(3).Then(x => S.Echo<string?>(Flow.Ok<string?>(\"v\" + x))).Then(s => S.Length(s))", 2)]
    [InlineData("S.Number(1).Then(x => S.Val<string?>(MaybeNull(x + 5))).Then(s => S.Length(s))", 5)]
    public async Task Generate_Should_KeepTheSlotOblivious_When_AnExplicitTypeArgumentHasAnnotationsDisabled(
        string body, int expected)
    {
        // arrange
        var test = CreateTest(body,
            """
            public static partial class S
            {
                [Step] public partial record Echo<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
                [Step] public partial record Val<T>(T Value) { private T Execute() => Value; }
            }
            """, nullable: NullableContextOptions.Disable);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Default));

        // act
        var run = test.Run();

        // assert
        var source = run.GetSource("Foam.PlanNodes.Composition.0");
        Assert.Contains("ParameterNode<global::System.String> Variable_s", source);
        AssertAnnotationWarnings(run);
        Assert.Equal(expected, await RunAsync(run, assertValid: false));
    }

    [Fact]
    public async Task Generate_Should_KeepTheChildOblivious_When_AConstructedFactoryHasAnnotationsDisabled()
    {
        // arrange
        var test = CreateTest("S.G8(S.Val<string?>(\"a\"))",
            """
            public static partial class S
            {
                [Step] public partial record Val<T>(T Value) { private T Execute() => Value; }
                [Step] public partial record Echo<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
                [Step] public partial record G8<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child.Map(x => Id(x)).Then(y => S.Echo(Flow.Ok(y)));
                    private static T Id(T value) => value;
                }
            }
            """, nullable: NullableContextOptions.Disable, resultType: "string");
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Default));

        // act
        var run = test.Run();

        // assert
        var source = run.GetSource("Foam.PlanNodes.Composition.0");
        Assert.Contains("G8<global::System.String>", source);
        AssertAnnotationWarnings(run);
        Assert.Equal("a", await RunAsync<string>(run,
            assembly => (IStep<string>)Activator.CreateInstance(assembly.GetType("Composition", throwOnError: true)!, 4)!,
            assertValid: false));
    }

    [Theory]
    [InlineData("(from x in S.Number(3) select x + 4).Then(y => S.Number(y * 2))", 14)]
    [InlineData("(from x in S.Number(3) let y = x + 4 select y).Then(z => S.Number(z * 2))", 14)]
    [InlineData(
        "(from x in S.Number(3) from y in S.Number(x + 1) let z = y * 2 select x + y + z).Then(n => S.Number(n))",
        15)]
    public async Task Generate_Should_PassTheProjection_When_ThenFollowsAQuery(string body, int expected)
    {
        // arrange
        var test = CreateTest(body);

        // act
        var value = await RunAsync(test.Run());

        // assert
        Assert.Equal(expected, value);
    }

    [Fact]
    public async Task Generate_Should_UseTheInnerSlot_When_AMapParameterShadowsAnOuterParameter()
    {
        // arrange
        var test = CreateTest(
            "S.Number(3).Then(x => S.Number(x + 4).Map(@x => x * 2).Then(y => S.Number(x + y)))");

        // act
        var run = test.Run();
        var value = await RunAsync(run);

        // assert
        Assert.Equal(17, value);
        var generated = run.GetSource("Foam.PlanNodes.Composition.0");
        Assert.Contains("Variable_x =", generated);
        Assert.Contains("Variable_x_ =", generated);
    }

    [Theory]
    [InlineData(
        "S.Number(3).Map(x => { var value = x + Offset; return value * 2; }).Then(y => S.Number(y))",
        14)]
    [InlineData(
        "S.Number(3).Then(x => S.Number(x + 4).Map(x => { var value = x * 2; return value; }).Then(y => S.Number(x + y)))",
        17)]
    [InlineData("S.Number(3).Map<int, long>(x => { return x + Offset; }).Then(y => S.Number((int)y))", 7)]
    [InlineData(
        "S.Number(3).Map(x => { if (x > 0) { return MaybeNull(x); } return \"!\"; }).Then(s => S.Length(s ?? \"none\"))",
        4)]
    public async Task Generate_Should_ComputeTheValue_When_AMapLambdaHasABlock(string body, int expected)
    {
        // arrange
        var test = CreateTest(body);

        // act
        var value = await RunAsync(test.Run());

        // assert
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("x + 2", "", 5)]
    [InlineData("Identity(x)", "", 3)]
    [InlineData("x + 2", ".Then(z => S.Number(z * 2))", 10)]
    public async Task Generate_Should_InferTheClosedWrapper_When_AComputedValueIsPassedToAGenericStep(
        string projection,
        string continuation,
        int expected)
    {
        // arrange
        var test = CreateTest(
            $"S.Number(3).Map(x => {projection}).Then(y => S.Echo(Flow.Ok(y))){continuation}",
            EchoStep);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Contains("global::S.Echo<global::System.Int32>", run.GetSource("Foam.PlanNodes.Composition.0"));
        Assert.Equal(expected, await RunAsync(run));
    }

    [Fact]
    public async Task Generate_Should_NameTheTypeParameter_When_AWrapperTakesAnItemOfThatType()
    {
        // arrange
        var test = CreateTest(
            "S.G(Flow.Ok(3))",
            """
            public static partial class S
            {
                [Step] public partial record Echo<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
                [Step] public partial record G<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child.Then(v => S.Number(3).Map(x => (Id(x), v)))
                        .Then(p => S.Echo(Flow.Ok(p.Item2)));
                    private static TItem Id<TItem>(TItem value) => value;
                }
            }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Equal(3, await RunAsync(run));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_RunTheProjection_When_AWrapperInputIsCompound(bool explicitType)
    {
        // arrange
        var typeArgument = explicitType ? "<int>" : "";
        var test = CreateTest($"S.Number(3).Map(x => x + 2).Then(y => S.Echo(Flow.Ok{typeArgument}(y + 1)))",
            EchoStep);

        // act
        var run = test.Run();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Equal(6, await RunAsync(run));
    }

    [Theory]
    [InlineData("S.Number(3).Map(x => (Value: x, Other: 0)).Then(t => S.Echo(Flow.Ok(t.Value)))")]
    [InlineData("from x in S.Number(3) let t = (Value: x, Other: 0) from n in S.Echo(Flow.Ok(t.Value)) select n")]
    public async Task Generate_Should_RunTheProjection_When_AWrapperInputIsATupleItem(string body)
    {
        // arrange
        var test = CreateTest(body,
            EchoStep);

        // act
        var run = test.Run();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Equal(3, await RunAsync(run));
    }

    [Fact]
    public async Task Generate_Should_RunTheProjection_When_AQueryIsPassedToAGenericWrapper()
    {
        // arrange
        var test = CreateTest(
            "S.Echo(from x in S.Number(3) select x + Offset)",
            EchoStep);

        // act
        var value = await RunAsync(test.Run());

        // assert
        Assert.Equal(7, value);
    }

    [Fact]
    public async Task Generate_Should_ShowTheAuthoredThrowLine_When_AMapBlockThrows()
    {
        // arrange
        const string throwStatement = "throw new System.InvalidOperationException(\"from the block\");";
        var test = CreateTest(
            $$"""
            S.Number(3).Map(x =>
            {
                var value = x + Offset;
                if (value == 7)
                {
                    {{throwStatement}}
                }
                return value;
            }).Then(y => S.Number(y))
            """);
        var run = test.Run();
        var source = Assert.Single(run.Input.SyntaxTrees).GetText(TestContext.Current.CancellationToken);
        var expectedLine =
            source
                .Lines.GetLineFromPosition(source.ToString().IndexOf(throwStatement, StringComparison.Ordinal))
                .LineNumber + 1;

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(run));

        // assert
        var frame = new StackTrace(exception, fNeedFileInfo: true).GetFrame(0)!;
        Assert.Equal("from the block", exception.Message);
        Assert.Equal("Steps.cs", frame.GetFileName());
        Assert.Equal(expectedLine, frame.GetFileLineNumber());
        Assert.StartsWith("Execute_Map_", frame.GetMethod()!.Name);
    }

    [Theory]
    [InlineData("S.Number(3).Map(x => { _ = S.Number(x); return x; })")]
    [InlineData("S.Number(3).Map(x => { return S.Number(x); }).Then(step => step)")]
    public async Task Analyze_Should_ReportStepAsData_When_AMapBlockUsesAStep(string body)
    {
        // arrange
        var test = CreateTest(body);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        var diagnostic = Assert.Single(diagnostics, d => d.Id == "FOAM205");
        Assert.All(diagnostics, d => Assert.Contains(d.Id, new[] { "FOAM205", "FOAM214" }));
        Assert.Equal(
            "S.Number(x)",
            diagnostic
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
    }

    [Theory]
    [InlineData("S.Number(3).Then(o => S.Number(10).Map(x => { var o = x * 2; return o; }).Then(y => S.Number(y)))", 20)]
    [InlineData("S.Number(3).Then(o => S.Number(10).Map(x => { var t = 0; foreach (var o in new[] { x, 1 }) t += o; return t; }))", 11)]
    [InlineData("S.Number(3).Then(o => S.Number(10).Map(x => { int.TryParse(\"5\", out var o); return x + o; }))", 15)]
    [InlineData("from o in S.Number(3) from z in S.Number(10).Map(x => { var o = x + 1; return o; }) select z", 11)]
    [InlineData("S.Number(3).Then(o => S.Number(10).Map(x => x is var o ? o : 0).Then(y => S.Number(y)))", 10)]
    [InlineData("S.Number(3).Then(o => S.Number(10).Map(x => { int F(int o) => o * 2; return F(x) + o; }))", 23)]
    [InlineData("S.Number(3).Then(o => S.Number(10).Map(x => { System.Func<int, int> f = o => o + 1; return f(x) + o; }))", 14)]
    [InlineData("S.Number(3).Then(o => S.Number(10).Map(x => { var o = x; o++; return o; }))", 11)]
    [InlineData("S.Number(3).Then(o => S.Number(10).Map(x => { var sum = x + o; return sum; }).Then(y => S.Number(y * 10 + o)))", 133)]
    public async Task Generate_Should_KeepSlotsSeparate_When_AProjectionDeclaresLocals(string body, int expected)
    {
        // arrange
        var test = CreateTest(body);

        // act
        var result = await RunAsync(test.Run());

        // assert
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("S.Number(3).Then(o => S.Number(10).Map(x => { o = o + 100; return x + o; }).Then(y => S.Number(y * 1000 + o)))", "o = o + 100")]
    [InlineData("S.Number(3).Then(o => S.Number(10).Map(x => (o += 100) + x).Then(y => S.Number(y * 1000 + o)))", "o += 100")]
    [InlineData("S.Number(3).Then(o => S.Number(10).Map(x => { o++; return x; }).Then(y => S.Number(y * 1000 + o)))", "o++")]
    [InlineData("S.Number(3).Then(o => S.Number(10).Map(x => { int.TryParse(\"77\", out o); return x; }).Then(y => S.Number(y * 1000 + o)))", "out o")]
    [InlineData("S.Number(3).Then(o => from x in S.Number(10) let y = ++o + x select y)", "++o")]
    [InlineData("S.Number(3).Then(o => from x in S.Number(10) select o++ + x)", "o++")]
    [InlineData("S.Number(3).Then(o => S.Number(10).Map(x => { (o, _) = (x, x); return x; }))", "(o, _) = (x, x)")]
    public void Generate_Should_ReportTheAuthoredWrite_When_AProjectionWritesAnOuterSlot(string body, string write)
    {
        // arrange
        var test = CreateTest(body);

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics, d => d.Id == "FOAM201");
        Assert.Contains("'o'", diagnostic.GetMessage());
        Assert.Equal(write, diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));
        AssertNoProjectionPlan(run);
    }

    [Theory]
    [InlineData("(A: x, B: 1)", "{ t.A = 100; return x; }", "t.A = 100")]
    [InlineData("(A: x, B: 1)", "t.A++ + x", "t.A++")]
    [InlineData("(A: x, B: 1)", "{ int.TryParse(\"7\", out t.A); return x; }", "out t.A")]
    [InlineData("(A: x, B: 1)", "{ ref int r = ref t.A; r = 100; return x; }", "ref t.A")]
    [InlineData("(P: (A: x, B: 1), C: 2)", "{ t.P.A = 100; return x; }", "t.P.A = 100")]
    [InlineData("new Counter { Count = x }", "{ t.Bump(); return x; }", "t.Bump()")]
    public void Generate_Should_RejectWrites_When_AnOuterSlotIsACopiedValue(string value, string body, string write)
    {
        // arrange
        var test = CreateTest($"S.Number(3).Map(x => {value}).Then(t => S.Number(10).Map(x => {body}))",
            "public struct Counter { public int Count; public void Bump() => Count++; }");

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics, d => d.Id == "FOAM201");
        Assert.Contains("The projection writes 't'", diagnostic.GetMessage());
        Assert.Equal(write, diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(diagnostic.Location.SourceSpan));
        AssertNoProjectionPlan(run);
    }

    [Theory]
    [InlineData("new Counter { Count = x }", "t")]
    [InlineData("(Counter: new Counter { Count = x }, x)", "t.Counter")]
    public async Task Generate_Should_AllowMemberWrites_When_TheReceiverIsAReference(string outer, string receiver)
    {
        // arrange
        var test = CreateTest($"S.Number(3).Map(x => {outer}).Then(t => "
            + $"S.Number(10).Map(x => {{ {receiver}.Count++; return x; }}).Then(x => S.Number({receiver}.Count)))",
            "public sealed class Counter { public int Count; }");

        // act
        var value = await RunAsync(test.Run());

        // assert
        Assert.Equal(4, value);
    }

    [Fact]
    public async Task Generate_Should_AllowMemberWrites_When_TheReceiverIsTheMapInput()
    {
        // arrange
        var test = CreateTest("S.Number(3).Map(x => (Value: x, Other: 0)).Map(t => { t.Value++; return t.Value; })");

        // act
        var value = await RunAsync(test.Run());

        // assert
        Assert.Equal(4, value);
    }

    [Theory]
    [InlineData("x")]
    [InlineData("(int x)")]
    public void Generate_Should_AskForARename_When_AProjectionBothReadsAndHidesASlot(string parameter)
    {
        // arrange
        var test = CreateTest($"S.Number(3).Then(o => S.Number(10).Map({parameter} => "
            + "{ var n = o; { var o = x; n += o; } return n + x; }).Then(y => S.Number(y)))");

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics, d => d.Id == "FOAM201");
        Assert.Contains("reads the outer variable 'o' and declares a local variable 'o'. Rename the local variable 'o'.",
            diagnostic.GetMessage());
        AssertNoProjectionPlan(run);
    }

    [Theory]
    [InlineData("S.Number(3).Map(x => { yield return x; }).Then(y => S.Number(1))", "CS1621")]
    [InlineData("S.Number(3).Map<int, int>(x => { return Missing(x); })", "CS0103")]
    [InlineData("S.Number(3).Map(x => { if (x > 0) return 1; }).Then(y => S.Number(y))", "CS1643")]
    [InlineData("S.Number(3).Map(x => { goto nowhere; }).Then(y => S.Number(1))", "CS0159")]
    [InlineData("S.Number(3).Map(x => { return; }).Then(y => S.Number(1))", "CS0411")]
    public void Generate_Should_NotCopyABlock_When_ItsErrorsWouldEscapeTheAuthoredLines(string body, string id)
    {
        // arrange
        var test = CreateTest(body);

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        if (id == "CS1621")
        {
            Assert.Empty(run.GeneratorDiagnostics);
        }
        else
        {
            Assert.Equal("FOAM201", Assert.Single(run.GeneratorDiagnostics).Id);
        }

        var error = Assert.Single(run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(id, error.Id);
        Assert.True(run.Input.ContainsSyntaxTree(error.Location.SourceTree));
        AssertNoProjectionPlan(run);
    }

    [Fact]
    public void Generate_Should_MapADuplicateError_When_AMapBlockHasAnInvalidConversion()
    {
        // arrange
        var test = CreateTest("S.Number(3).Map(x => { string s = x; return s.Length; }).Then(y => S.Number(y))");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var errors = run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        var authored = Assert.Single(errors, d => run.Input.ContainsSyntaxTree(d.Location.SourceTree));
        var copied = Assert.Single(errors, d => !run.Input.ContainsSyntaxTree(d.Location.SourceTree));
        Assert.Equal("CS0029", authored.Id);
        Assert.Equal(authored.Id, copied.Id);
        var location = authored.Location.GetMappedLineSpan();
        var mapped = copied.Location.GetMappedLineSpan();
        Assert.Equal(location.Path, mapped.Path);
        Assert.Equal(location.StartLinePosition.Line, mapped.StartLinePosition.Line);
    }

    [Theory]
    [InlineData("{ if (x > 0) return x; else return 0; }", 3)]
    [InlineData("{ while (true) { return x; } }", 3)]
    [InlineData("{ switch (x) { case 0: return 1; default: return x; } }", 3)]
    [InlineData("{ System.Action action = () => { return; }; action(); return x; }", 3)]
    [InlineData("{ void Increment() { x++; return; } Increment(); return x; }", 4)]
    public async Task Generate_Should_KeepAllExecutionPathsEqual_When_AMapBlockReturnsOnEveryPath(string block, int expected)
    {
        // arrange
        var test = CreateTest($"S.Number(3).Map(x => {block}).Then(y => S.Number(y))");

        // act
        var value = await RunAsync(test.Run());

        // assert
        Assert.Equal(expected, value);
    }

    [Fact]
    public void Generate_Should_LowerAThrowOnlyMap_When_TheResultTypeIsExplicit()
    {
        // arrange
        var test = CreateTest("S.Number(3).Map<int, int>(x => { throw new System.InvalidOperationException(); })");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Contains(run.Result.GeneratedSources, source => source.HintName == "Foam.PlanNodes.Composition.0.g.cs");
    }

    [Fact]
    public void Generate_Should_ReportARejection_When_ABindingErrorMightDisappearAfterGeneration()
    {
        // arrange
        var test = CreateTest("Flow.Ok(3).Map(x => { _ = global::Steps.Number(x); return x; })", leaves: LegacyLeaves);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM201", Assert.Single(run.GeneratorDiagnostics).Id);
        AssertNoProjectionPlan(run);
    }

    [Theory]
    [InlineData("global::S.Number(x)", false)]
    [InlineData("S.Number(x)", false)]
    [InlineData("Steps.Number(x)", true)]
    public async Task Analyze_Should_RejectAnUnexecutedStep_When_AMapBlockDiscardsAFactoryCall(string call, bool legacy)
    {
        // arrange
        var test = CreateTest($"Flow.Ok(3).Map(x => {{ _ = {call}; return x; }})",
            leaves: legacy ? LegacyLeaves : Leaves);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM205", issue.Id);
        Assert.Equal(call, issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(issue.Location.SourceSpan));
    }

    [Fact]
    public void Generate_Should_RejectAMissingFactory_When_AMapBlockCallsAGroup()
    {
        // arrange
        var test = CreateTest("Flow.Ok(3).Map(x => { _ = global::S.Missing(x); return x; })");

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM201", Assert.Single(run.GeneratorDiagnostics).Id);
        AssertNoProjectionPlan(run);
    }

    [Fact]
    public async Task Compile_Should_RejectAnInvalidArgument_When_AMapBlockCallsAGroupedFactory()
    {
        // arrange
        var test = CreateTest("Flow.Ok(3).Map(x => { _ = S.Number(\"text\"); return x; })");

        // act
        var run = test.Run();
        var issues = await run.Output.WithAnalyzers(FoamAnalyzerSet.All)
            .GetAllDiagnosticsAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var errors = issues.Where(static issue => issue.Severity == DiagnosticSeverity.Error && !issue.IsSuppressed);
        Assert.Collection(
            errors.Select(static issue => issue.Id),
            id => Assert.Equal("CS1503", id),
            id => Assert.Equal("CS1503", id));
    }

    [Fact]
    public void Analyze_Should_ReportTheWrite_When_AnArgumentChangesAPlanValue()
    {
        // arrange
        var test = CreateTest("S.Number(3).Then(o => S.Number(o++).Then(y => S.Number(y * 1000 + o)))");

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", diagnostic.Id);
        Assert.Contains("The expression writes 'o', a value from the composition.", diagnostic.GetMessage());
        Assert.Contains("Compute the new value with let or Map, or change it inside a leaf.", diagnostic.GetMessage());
        Assert.Equal("o++", diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(diagnostic.Location.SourceSpan));
        AssertNoProjectionPlan(run);
    }

    [Theory]
    [InlineData("S.Number(3).Then(o => S.Number(o = 4))", "o = 4", "o")]
    [InlineData("S.Number(3).Then(o => new S.Number(o -= 2))", "o -= 2", "o")]
    [InlineData("S.Number(3).Then(o => Flow.Ok(--o))", "--o", "o")]
    [InlineData("S.Number(3).Then(o => S.Number(Bump(ref o)))", "ref o", "o")]
    [InlineData("S.Number(3).Then(o => S.Number(int.TryParse(\"4\", out o) ? o : 0))", "out o", "o")]
    [InlineData("S.Number(3).Then(o => S.Number(Apply(() => o++)))", "o++", "o")]
    [InlineData("S.Number(3).Map(x => new Counter { Value = x }).Then(c => S.Number(c.Value++))", "c.Value++", "c")]
    [InlineData("S.Number(3).Map(x => new Counter { Value = x }).Then(c => S.Number(c.Bump()))", "c.Bump()", "c")]
    [InlineData("from c in S.CounterLeaf(3) from y in S.Number(c.Bump()) select y", "c.Bump()", "c")]
    [InlineData("S.Number(3).Then(o => o++ > 0 ? S.Number(1) : S.Number(2))", "o++", "o")]
    [InlineData("S.Number(3).Then(o => o++ switch { 3 => S.Number(1), _ => S.Number(2) })", "o++", "o")]
    [InlineData("S.Number(3).Then(o => o switch { 3 when o++ > 0 => S.Number(1), _ => S.Number(2) })", "o++", "o")]
    [InlineData("S.Number(3).Then(o => from x in S.Number(10) where S.Clean(o++) select x)", "o++", "o")]
    [InlineData("S.Number(3).Then(o => S.FailNumber().OrElse(_ => S.Number(o++)))", "o++", "o")]
    [InlineData("S.Number(3).Then(o => S.FailNumber().MapError(_ => new Denied(o++)))", "o++", "o")]
    [InlineData("Flow.Using(S.CounterLeaf(3), c => S.Number(c.Bump()), c => Flow.Ok().Do(_ => Flow.Ok()))", "c.Bump()", "c")]
    [InlineData("Flow.Using(S.CounterLeaf(3), c => S.Number(c.Value), c => S.Clean(c.Bump()))", "c.Bump()", "c")]
    [InlineData("S.Number(3).Then(o => Flow.Provide<int, int>(S.Number(o), o++))", "o++", "o")]
    [InlineData("S.Number(3).Then(o => Flow.When(o++ > 0, S.Clean(0)).Then(_ => S.Number(o)))", "o++", "o")]
    [InlineData(
        "S.Number(3).Then(o => Flow.When(action: S.Clean(0), condition: o++ > 0).Then(_ => S.Number(o)))",
        "o++",
        "o")]
    [InlineData("S.Number(3).Then(o => S.Number(o).Finally(S.Clean(o++)))", "o++", "o")]
    public void Analyze_Should_ReportTheAuthoredWrite_When_ACopiedExpressionChangesAPlanValue(
        string body, string write, string slot)
    {
        // arrange
        var test = CreateTest(body, """
            public struct Counter { public int Value; public int Bump() => Value++; }
            public record Denied(int Value);
            public static partial class S
            {
                [Step] public partial record CounterLeaf(int Value) { private Counter Execute() => new() { Value = Value }; }
                [Step] public partial record Clean(int Value) { private Unit Execute() => default; }
                [Step] public partial record FailNumber { private Result<int> Execute() => Flow.Error(new Denied(0)); }
            }
            """);
        test.Add("public partial record Composition { private static int Bump(ref int x) => x++; "
            + "private static int Apply(System.Func<int> f) => f(); }", "Helpers.cs");

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", diagnostic.Id);
        Assert.Contains($"The expression writes '{slot}', a value from the composition.", diagnostic.GetMessage());
        Assert.Equal(write, diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(diagnostic.Location.SourceSpan));
        AssertNoProjectionPlan(run);
    }

    [Theory]
    [InlineData("S.Number(3).Then(o => S.Number(((System.Func<int, int>)(o => ++o))(o)))", 4)]
    [InlineData("S.Number(3).Then(o => S.Number(int.TryParse(\"4\", out var z) ? o + z : 0))", 7)]
    [InlineData("S.Number(3).Then(o => S.Number(o.ToString().Length))", 1)]
    [InlineData("S.Number(3).Map(x => (x, x)).Then(t => S.Number(t.ToString().Length))", 6)]
    [InlineData("S.Number(3).Map(x => new Counter { Value = x }).Then(c => S.Number(c.ToString().Length))", 1)]
    [InlineData("S.Number(3).Map(x => new Counter { Value = x }).Then(c => S.Number(c.Read()))", 3)]
    [InlineData("S.Number(3).Map(x => new Box<int[]>(new[] { x })).Then(b => S.Number(b.Value[0] = 4))", 4)]
    [InlineData("S.Number(3).Map(x => (Values: new[] { x }, x)).Then(t => S.Number(t.Values[0] = 4))", 4)]
    [InlineData("S.Number(3).Then(Value => S.Number(new Counter { Value = 7 }.Read() + Value))", 10)]
    public async Task Generate_Should_KeepAllExecutionPathsEqual_When_AnArgumentDoesNotWriteAPlanValue(
        string body, int expected)
    {
        // arrange
        var test = CreateTest(body, """
            public struct Counter
            {
                public int Value;
                public readonly int Read() => Value;
                public override string ToString() => Value.ToString();
            }
            """);

        // act
        var result = await RunAsync(test.Run());

        // assert
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("S.Number(3).Then(o => S.Number(10).Map(x => x + o.BumpRef()).Then(y => S.Number(y * 1000 + o)))", "o.BumpRef()", true)]
    [InlineData("S.Number(3).Map(x => new ReadonlyCounter(x)).Then(r => S.Number(10).Map(x => x + r.BumpRo()).Then(y => S.Number(y * 1000 + r.Value)))", "r.BumpRo()", true)]
    [InlineData("S.Number(3).Then(o => S.Number(o.BumpRef()).Then(y => S.Number(y * 1000 + o)))", "o.BumpRef()")]
    [InlineData("S.Number(3).Then(o => (o.BumpRef() > 3 ? S.Number(1) : S.Number(2)).Then(y => S.Number(y * 1000 + o)))", "o.BumpRef()")]
    [InlineData("S.Number(3).Map(x => new ReadonlyCounter(x)).Then(r => S.Number(r.BumpRo()).Then(y => S.Number(y * 1000 + r.Value)))", "r.BumpRo()")]
    [InlineData("S.Number(3).Map(x => new System.DateTime(2000, 1, x)).Then(d => S.Number(d.BumpDate()).Then(y => S.Number(y * 1000 + d.Day)))", "d.BumpDate()")]
    [InlineData("S.Number(3).Then(o => S.Number(o.BumpBlock()))", "o.BumpBlock()")]
    [InlineData("S.Number(3).Then(o => S.Number(10).Map(x => x + o.BumpBlock()))", "o.BumpBlock()", true)]
    [InlineData("S.Number(3).Map(x => new ReadonlyCounter(x)).Then(r => S.Number(r.ReadOrBump(1)))", "r.ReadOrBump(1)")]
    public void Analyze_Should_ReportTheCall_When_ARefExtensionWritesTheReceiver(
        string body, string write, bool projection = false)
    {
        // arrange
        var test = CreateTest(body, """
            public readonly record struct ReadonlyCounter(int Value)
            {
                public int ReadOrBump(string value) => Value + value.Length;
            }
            public static class CounterExtensions
            {
                public static int BumpRef(this ref int value) => ++value;
                public static int BumpRo(this ref ReadonlyCounter value)
                    => (value = new(value.Value + 1)).Value;
                public static int BumpDate(this ref System.DateTime value) => (value = value.AddDays(1)).Day;
                public static int ReadOrBump(this ref ReadonlyCounter value, int increment)
                    => (value = new(value.Value + increment)).Value;
                extension(ref int value)
                {
                    public int BumpBlock() => ++value;
                }
            }
            """);

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", diagnostic.Id);
        Assert.Contains(projection ? "The projection writes" : "The expression writes", diagnostic.GetMessage());
        Assert.Equal(write, diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(diagnostic.Location.SourceSpan));
        AssertNoProjectionPlan(run);
    }

    [Theory]
    [InlineData("S.Number(3).Then(o => S.Number(o.Bumped).Then(y => S.Number(y * 1000 + o)))", "o.Bumped")]
    [InlineData("S.Number(3).Then(o => S.Number(10).Map(x => x + o.Bumped).Then(y => S.Number(y * 1000 + o)))", "o.Bumped", true)]
    [InlineData("S.Number(3).Map(x => new Wrapper { F = x }).Then(w => S.Number(w.F.Bumped).Then(y => S.Number(y * 1000 + w.F)))", "w.F.Bumped")]
    [InlineData("S.Number(3).Then(o => S.Number(o.Bumped.ToString().Length))", "o.Bumped")]
    public void Analyze_Should_ReportTheAccess_When_ARefExtensionPropertyWritesTheReceiver(
        string body, string access, bool projection = false)
    {
        // arrange
        var test = CreateTest(body, """
            public struct Wrapper { public int F; }
            public static class CounterExtensions
            {
                extension(ref int value)
                {
                    public int Bumped => ++value;
                }
            }
            """);

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", diagnostic.Id);
        Assert.Contains(projection ? "The projection writes" : "The expression writes", diagnostic.GetMessage());
        Assert.Equal(access, diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(diagnostic.Location.SourceSpan));
        AssertNoProjectionPlan(run);
    }

    [Theory]
    [InlineData("S.Number(3).Then(o => S.Number(o[2]).Then(y => S.Number(y * 1000 + o)))", "o[2]")]
    [InlineData("S.Number(3).Then(o => S.Number(10).Map(x => x + o[2]).Then(y => S.Number(y * 1000 + o)))", "o[2]", true)]
    [InlineData("S.Number(3).Map(x => new Wrapper { F = x }).Then(w => S.Number(w.F[2]).Then(y => S.Number(y * 1000 + w.F)))", "w.F[2]")]
    [InlineData("S.Number(3).Then(o => S.Number(o[2].ToString().Length))", "o[2]")]
    public void Analyze_Should_ReportTheAccess_When_ARefExtensionIndexerWritesTheReceiver(
        string body, string access, bool projection = false)
    {
        // arrange
        var test = CreateTest(body, """
            public struct Wrapper { public int F; }
            public static class Indexers
            {
                extension(ref int value)
                {
                    public int this[int index] => value += index;
                }
            }
            """);

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", diagnostic.Id);
        Assert.Contains(projection ? "The projection writes" : "The expression writes", diagnostic.GetMessage());
        Assert.Equal(access, diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(diagnostic.Location.SourceSpan));
        AssertNoProjectionPlan(run);
    }

    [Theory]
    [InlineData("S.Number(3).Map(x => new Ordinary { Value = x }).Then(o => S.Number(o[2]))", 5)]
    [InlineData("S.Number(3).Then(o => S.Number(o[2]).Then(y => S.Number(y * 1000 + o)))", 5003)]
    [InlineData("S.Number(3).Map(x => new WithExtension { Value = x }).Then(o => S.Number(o[2]).Then(y => S.Number(y * 1000 + o.Value)))", 5003)]
    public async Task Generate_Should_KeepAllExecutionPathsEqual_When_AnIndexerDoesNotWrite(string body, int expected)
    {
        // arrange
        var test = CreateTest(body, """
            public struct Ordinary
            {
                public int Value;
                public int this[int index] => Value + index;
            }
            public struct WithExtension
            {
                public int Value;
                public int this[int index] => Value + index;
            }
            public static class Indexers
            {
                extension(int value)
                {
                    public int this[int index] => value + index;
                }
                extension(ref WithExtension value)
                {
                    public int this[int index] => value.Value += index;
                }
            }
            """);

        // act
        var result = await RunAsync(test.Run());

        // assert
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("S.Number(3).Map(x => new System.Collections.Generic.List<int> { x }.GetEnumerator()).Then(e => S.Number(e.MoveNext() ? 1 : 0))", "e.MoveNext()")]
    [InlineData("S.Number(3).Map(x => new System.Collections.Generic.List<int> { x }.GetEnumerator()).Then(e => S.Number(10).Map(x => e.MoveNext() ? x : 0))", "e.MoveNext()")]
    [InlineData("S.Number(3).Map(x => new System.ArraySegment<int>(new[] { x }).GetEnumerator()).Then(e => S.Number(e.MoveNext() ? 1 : 0))", "e.MoveNext()")]
    [InlineData("S.Number(3).Map(x => new System.ArraySegment<int>(new[] { x }).GetEnumerator()).Then(e => S.Number(10).Map(x => e.MoveNext() ? x : 0))", "e.MoveNext()")]
    [InlineData("S.Number(3).Map(x => new System.HashCode()).Then(h => S.Number(ReceiverProbe.Apply(() => h.Add(3))))", "h.Add(3)")]
    [InlineData("S.Number(3).Map(x => new System.HashCode()).Then(h => S.Number(10).Map(x => { h.Add(x); return x; }))", "h.Add(x)")]
    public void Analyze_Should_ReportTheCall_When_AFrameworkStructMethodCanWrite(string body, string call)
    {
        // arrange
        var test = CreateTest(body, """
            public static class ReceiverProbe
            {
                public static int Apply(System.Action action) { action(); return 0; }
            }
            """);

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", diagnostic.Id);
        Assert.Equal(call, diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(diagnostic.Location.SourceSpan));
        AssertNoProjectionPlan(run);
    }

    [Theory]
    [InlineData("S.Number(3).Map(x => new System.DateTime(2000, 1, x)).Then(d => S.Number(2).Then(days => S.Number(d.AddDays(days).Day)))", 5)]
    [InlineData("S.Number(3).Then(o => S.Number(o.NextValue).Then(y => S.Number(y * 1000 + o)))", 4003)]
    [InlineData("S.Number(3).Map(x => new Counter { Value = x }).Then(c => S.Number(c.Read))", 3)]
    [InlineData("S.Number(3).Map(x => (System.DayOfWeek)x).Then(e => S.Number(e.HasFlag(System.DayOfWeek.Monday) ? 1 : 0))", 1)]
    [InlineData("S.Number(3).Map(x => (System.DayOfWeek)x).Then(e => S.Number(e.ToString(\"D\").Length))", 1)]
    [InlineData("S.Number(3).Map(x => (System.DayOfWeek)x).Then(e => S.Number(e.CompareTo(System.DayOfWeek.Monday)))", 1)]
    [InlineData("S.Number(3).Map(x => (System.DayOfWeek)x).Then(e => S.Number((int)e.GetTypeCode()))", (int)TypeCode.Int32)]
    [InlineData("S.Number(3).Map(x => (Flags)x).Then(e => S.Number(10).Map(x => e.HasFlag(Flags.First) ? x : 0))", 10)]
    [InlineData("S.Number(3).Map(x => (x, 1)).Then(t => S.Number(t.Equals((3, 1)) ? 1 : 0))", 1)]
    [InlineData("S.Number(3).Map(x => (x, 1)).Then(t => S.Number(10).Map(x => t.Equals((3, 1)) ? x : 0))", 10)]
    [InlineData("S.Number(3).Map(x => (x, 1)).Then(t => S.Number(t.CompareTo((3, 1))))", 0)]
    [InlineData("S.Number(3).Map(x => (x, 1)).Then(t => S.Number(10).Map(x => t.CompareTo((3, 1)) + x))", 10)]
    [InlineData("S.Number(3).Map(x => new Counter { Value = x }).Then(c => S.Number(c.Read + c[1]))", 7)]
    [InlineData("S.Number(3).Map(x => new Counter { Value = x }).Then(c => S.Number(c.Overload()))", 3)]
    public async Task Generate_Should_KeepAllExecutionPathsEqual_When_TheReceiverCallIsAllowed(string body, int expected)
    {
        // arrange
        var test = CreateTest(body, """
            [System.Flags] public enum Flags { First = 1, Second = 2 }
            public struct Counter
            {
                public int Value;
                public int Read => Value;
                public int this[int index] => Value + index;
                public readonly int Overload() => Value;
                public int Overload(int delta) => Value += delta;
            }
            public static class ReceiverExtensions
            {
                extension(int value)
                {
                    public int NextValue => value + 1;
                }
                extension(ref Counter value)
                {
                    public int Read => ++value.Value;
                }
            }
            """);

        // act
        var result = await RunAsync(test.Run());

        // assert
        Assert.Equal(expected, result);
    }

    private static void AssertNoProjectionPlan(RunResult run)
    {
        Assert.DoesNotContain(run.Result.GeneratedSources, source => source.HintName == "Foam.PlanNodes.Composition.0.g.cs");
        Assert.DoesNotContain(run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            d => d.Severity == DiagnosticSeverity.Error && d.Location.SourceTree is { } tree
                && !run.Input.ContainsSyntaxTree(tree));
    }

    private static Task<int> RunAsync(RunResult run, Func<Assembly, IStep<int>>? createStep = null,
        bool assertValid = true)
        => RunAsync<int>(run, createStep, assertValid);

    private static async Task<T> RunAsync<T>(RunResult run, Func<Assembly, IStep<T>>? createStep, bool assertValid = true)
    {
        if (assertValid)
        {
            run.AssertValid();
        }
        Assert.Empty(await run.AnalyzeAsync());
        using var image = new MemoryStream();
        using var symbols = new MemoryStream();
        var input = Assert.Single(run.Input.SyntaxTrees);
        var encoded = CSharpSyntaxTree.Create(
            (CSharpSyntaxNode)input.GetRoot(TestContext.Current.CancellationToken),
            (CSharpParseOptions)input.Options,
            input.FilePath,
            Encoding.UTF8);
        var output = run.Output.ReplaceSyntaxTree(input, encoded);
        var emission = output.Emit(
            image,
            symbols,
            options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emission.Success, string.Join(Environment.NewLine, emission.Diagnostics));
        image.Position = 0;
        symbols.Position = 0;
        var loadContext = new AssemblyLoadContext(nameof(ComputedProjectionTests), isCollectible: true);
        try
        {
            var assembly = loadContext.LoadFromStream(image, symbols);
            var step = createStep?.Invoke(assembly)
                ?? (IStep<T>)Activator.CreateInstance(assembly.GetType("Composition", throwOnError: true)!, 4)!;
            var type = step.GetType();
            var cancellationToken = TestContext.Current.CancellationToken;
            var context = StepRuntime.Default.CreateContext(cancellationToken: cancellationToken);
            var value = (await TestExecutor.ExecuteAsync(step, cancellationToken: cancellationToken)).Value;
            var authored = (IStep<T>)type.GetMethod("Execute", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(step, null)!;
            var authoredResult = await TestExecutor.ExecuteAsync(authored, cancellationToken: cancellationToken);
            Assert.Equal(value, authoredResult.Value);
            var plan = type.GetProperty("Plan", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
            var runPlan = typeof(ComputedProjectionTests).GetMethod(nameof(AssertPlanParity),
                BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type, typeof(T));
            await (Task)runPlan.Invoke(null, [plan, step, context, value, createStep is not null])!;
            return value;
        }
        finally
        {
            loadContext.Unload();
        }
    }

    private static async Task AssertPlanParity<TRoot, T>(Plan<TRoot, T> plan, TRoot step, StepContext context, T value, bool requireCompiled)
        where TRoot : IStep<T>
    {
        if (requireCompiled)
        {
            Assert.True(plan.Root.HasCompiledMethod);
        }
        Assert.Equal(value, (await context.Runtime.RunAsync(plan, step, context)).Value);
        var walked = plan.RewriteWithoutCompiledMethods();
        Assert.Equal(value, (await context.Runtime.RunAsync(walked, step, context)).Value);
    }

    private static void AssertAnnotationWarnings(RunResult run)
    {
        var warnings = run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning).ToArray();
        Assert.Contains(warnings, diagnostic => diagnostic.Id == "CS8632"
            && run.Input.ContainsSyntaxTree(diagnostic.Location.SourceTree));
        Assert.DoesNotContain(warnings, static diagnostic => diagnostic.Id == "CS8669");
    }

    private static void AssertOnlyMappedConstraintWarning(RunResult run)
    {
        Assert.Empty(run.GeneratorDiagnostics);
        var diagnostics = run.Output.GetDiagnostics(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(diagnostics, static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var warnings = diagnostics.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Warning).ToArray();
        var authored = Assert.Single(warnings, diagnostic => diagnostic.Id == "CS8714"
            && run.Input.ContainsSyntaxTree(diagnostic.Location.SourceTree));
        var expected = authored.Location.GetMappedLineSpan();
        var generated = warnings.Where(diagnostic => !run.Input.ContainsSyntaxTree(diagnostic.Location.SourceTree)).ToArray();
        Assert.DoesNotContain(generated, static diagnostic =>
            diagnostic.Location.GetMappedLineSpan().Path.EndsWith(".g.cs", StringComparison.Ordinal));
        var copied = Assert.Single(generated);
        Assert.Equal(authored.Id, copied.Id);
        Assert.Equal(expected.Path, copied.Location.GetMappedLineSpan().Path);
        Assert.Equal(expected.Span, copied.Location.GetMappedLineSpan().Span);
    }

    private static CompilationTest CreateTest(
        string body,
        string declarations = "",
        NullableContextOptions nullable = NullableContextOptions.Enable,
        string resultType = "int",
        string leaves = Leaves)
    {
        var annotation = nullable == NullableContextOptions.Enable ? "?" : "";
        var test = new CompilationTest(
            $$"""
            {{leaves}}
            public record Box<T>(T Value);
            {{declarations}}
            [Step] public partial record Composition(int Offset)
            {
                private IStep<{{resultType}}> Execute() => {{body}};
                private static int ReadNumber() => 1;
                private static T Identity<T>(T value) => value;
                private static Box<T> Wrap<T>(T value) => new(value);
                private static Box<string{{annotation}}> ReadBox(int x) => new(MaybeNull(x));
                private static System.Collections.Generic.List<string{{annotation}}> ReadList(int x) => [MaybeNull(x)];
                private static string{{annotation}} MaybeNull(int x) => x > 5 ? "large" : null;
            }
            """);
        test.SetOptions(
            test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error)
                .WithOptimizationLevel(OptimizationLevel.Release)
                .WithNullableContextOptions(nullable));
        return test;
    }
}
