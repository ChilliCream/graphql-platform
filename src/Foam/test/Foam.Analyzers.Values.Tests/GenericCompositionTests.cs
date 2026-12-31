using System.Reflection;
using System.Runtime.Loader;
using Foam.Testing;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class GenericCompositionTests
{
    [Theory]
    // Guards: these two shapes preserve the child's value identity even on master.
    [InlineData("Child.Map(t => t)")]
    [InlineData("Child.Then(v => Flow.Ok(v)).Map(t => t)")]
    [InlineData("Child.Map(v => (v, 1)).Map(t => t.Item1)")]
    [InlineData("Child.Then(v => Flow.Ok((v, 1))).Map(t => t.Item1)")]
    [InlineData("Child.Then(v => Flow.Ok<(T, int)>((v, 1))).Map(t => t.Item1)")]
    [InlineData("Child.Then(v => Flow.Ok((v, 1))).Map(t => t.Item1).Map(u => u)")]
    public async Task Generate_Should_SubstituteTypeArguments_When_AGenericCompositionIsCalled(string body)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            public static partial class S
            {
                [Step] public partial record A(int X) { private int Execute() => X; }
                [Step] public partial record Gen<T>(IStep<T> Child) { private IStep<T> Execute() => {{body}}; }
            }
            [Step] public partial record Read { private IStep<int> Execute() => S.Gen(S.A(5)).Map(x => x + 1); }
            """);

        // act
        var run = test.Run();

        // assert
        await AssertRunsAsync(run, 6);
    }

    [Fact]
    public async Task Generate_Should_KeepBothTypeArguments_When_ACompositionCallsAnotherWithSwappedArguments()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            public static partial class S
            {
                [Step] public partial record Gen<A, B>(IStep<A> Child, B Second)
                {
                    private IStep<A> Execute() => Child.Map(value => (value, Second)).Map(pair => pair.value);
                }
                [Step] public partial record Swap<A, B>(IStep<A> Child, B Second)
                {
                    private IStep<A> Execute() => Child.Then(first =>
                        S.Gen<B, A>(Flow.Ok<B>(Second), first).Map(second =>
                            System.Collections.Generic.EqualityComparer<B>.Default.Equals(second, Second) ? first : default!));
                }
            }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => S.Swap<int, string>(Flow.Ok(5), "abc").Map(x => x + 1);
            }
            """);

        // act
        var run = test.Run();

        // assert
        await AssertRunsAsync(run, 6);
    }

    [Theory]
    [InlineData("int[]", "new[] { 5 }", "x[0]")]
    [InlineData("List<int>", "new List<int> { 5 }", "x[0]")]
    [InlineData("Outer<int>.Inner<List<int>>", "new Outer<int>.Inner<List<int>>([5])", "x.Value[0]")]
    [InlineData("(int Value, global::T Other)", "(3, new global::T(2))", "x.Value + x.Other.Value")]
    [InlineData("int?", "5", "x.GetValueOrDefault()")]
    [InlineData("string?", "\"hello\"", "x?.Length ?? 0")]
    public async Task Generate_Should_UseTheConstructedResult_When_TheTypeArgumentHasStructure(
        string type, string value, string project)
    {
        // arrange
        var test = new CompilationTest($$"""
            using System.Collections.Generic;
            using Foam;
            public record T(int Value);
            public sealed class Outer<T> { public record Inner<U>(U Value); }
            public static partial class S
            {
                [Step] public partial record Gen<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child.Map(value => (value, 1)).Map(pair => pair.value);
                }
            }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => S.Gen<{{type}}>(Flow.Ok<{{type}}>({{value}})).Map(x => {{project}});
            }
            """);

        // act
        var run = test.Run();

        // assert
        await AssertRunsAsync(run, 5);
    }

    [Theory]
    [InlineData("ForEach(new[] { 2, 3 }, l => Same(l)).Map(x => x[0] + x[1])")]
    [InlineData("ForEach(new[] { 2, 3 }, l => Same<int>(l)).Map(x => x[0] + x[1])")]
    [InlineData("ForEach(new[] { 2, 3 }, (int l) => Same(l)).Map(x => x[0] + x[1])")]
    [InlineData("ForEach(new[] { 2, 3 }, l => Same(l).Map(v => v)).Map(x => x[0] + x[1])")]
    [InlineData("ForEach(new[] { 2, 3 }, l => l > 0 ? Same(l) : Same(0)).Map(x => x[0] + x[1])")]
    [InlineData("ForEach(new[] { 2, 3 }, l => Flow.Ok(l).Then(v => Same(v))).Map(x => x[0] + x[1])")]
    [InlineData("WhenAll(Same(new[] { 2 }[0]), Same(new[] { 3 }[0])).Map(x => x.Item1 + x.Item2)")]
    [InlineData("WhenAll(Same<int>(new[] { 2 }[0]), Same<int>(new[] { 3 }[0])).Map(x => x.Item1 + x.Item2)")]
    [InlineData("Same(new[] { 5 }[0]).Map(v => v)")]
    [InlineData("Ok(5).Then(l => Same(l))")]
    [InlineData("Ok(5).Then(l => Same<int>(l))")]
    [InlineData("from a in Same(new[] { 2 }[0]) from b in Same(new[] { 3 }[0]) select a + b")]
    public async Task Generate_Should_InferTheTypeArgument_When_AGenericStepIsCalledInABody(string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static SExtensions;
            public static partial class S
            {
                [Step] public partial record Same<T>(T Value) { private T Execute() => Value; }
            }
            [Step] public partial record Read { private IStep<int> Execute() => {{body}}; }
            """);

        // act
        var run = test.Run();

        // assert
        await AssertRunsAsync(run, 5);
    }

    [Theory]
    [InlineData("ValueTask<T>", "new(Value)", "x[0] + x[1]")]
    [InlineData("List<T>", "[Value]", "x[0][0] + x[1][0]")]
    [InlineData("(T Item, int Other)", "(Value, 0)", "x[0].Item + x[1].Item")]
    public async Task Generate_Should_InferTheResult_When_TheGenericResultContainsTheTypeParameter(
        string result,
        string value,
        string project)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            using static SExtensions;
            public static partial class S
            {
                [Step] public partial record Same<T>(T Value) { private {{result}} Execute() => {{value}}; }
            }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => ForEach(new[] { 2, 3 }, l => Same(l)).Map(x => {{project}});
            }
            """);

        // act
        var run = test.Run();

        // assert
        await AssertRunsAsync(run, 5);
    }

    [Theory]
    [InlineData("Max(new[] { 5 }[0], 0L).Map(x => (int)x)")]
    [InlineData("from x in Max(new[] { 5 }[0], 0L) select (int)x")]
    [InlineData("ForEach(new[] { 2, 3 }, l => Max(l, 0L)).Map(x => (int)(x[0] + x[1]))")]
    [InlineData("ForEach(new[] { 2, 3 }, l => Max(0L, l)).Map(x => (int)(x[0] + x[1]))")]
    [InlineData("ForEach(new[] { 2, 3 }, l => Both(l, 0L)).Map(x => (int)(x[0][0] + x[1][0]))")]
    [InlineData("Ok(5).Then(l => Max(l, 0L)).Map(x => (int)x)")]
    [InlineData("WhenAll(Max(new[] { 2 }[0], 0L), Max(0L, new[] { 3 }[0])).Map(x => (int)(x.Item1 + x.Item2))")]
    [InlineData("Last(new[] { 1 }[0], \"a\", (object)5).Map(x => (int)x)")]
    public async Task Generate_Should_InferTheCommonType_When_TheArgumentTypesDiffer(string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System.Collections.Generic;
            using Foam;
            using static Foam.Flow;
            using static SExtensions;
            public static partial class S
            {
                [Step] public partial record Max<T>(T Left, T Right)
                {
                    private T Execute() => Comparer<T>.Default.Compare(Left, Right) < 0 ? Right : Left;
                }
                [Step] public partial record Both<T>(T Left, T Right) { private List<T> Execute() => [Left, Right]; }
                [Step] public partial record Last<T>(T First, T Second, T Third) { private T Execute() => Third; }
            }
            [Step] public partial record Read { private IStep<int> Execute() => {{body}}; }
            """);

        // act
        var run = test.Run();

        // assert
        await AssertRunsAsync(run, 5);
    }

    [Fact]
    public void Generate_Should_ReportAtTheCall_When_TheArgumentTypesHaveNoCommonType()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            using static SExtensions;
            public static partial class S
            {
                [Step] public partial record Both<T>(T Left, T Right) { private T Execute() => Left; }
            }
            [Step] public partial record Read
            {
                private IStep<object> Execute() => ForEach(new[] { 1 }, l => Both(l, "a")).Map(x => (object)x);
            }
            """);

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM206", diagnostic.Id);
        Assert.Equal(
            "Both(l, \"a\")",
            diagnostic
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
    }

    [Fact]
    public async Task Generate_Should_UseTheOwnerTypeParameter_When_TheCalledStepUsesTheSameName()
    {
        // arrange
        var test = new CompilationTest(
            """
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            using static SExtensions;
            public static partial class S
            {
                [Step] public partial record Same<T>(T Value) { private ValueTask<T> Execute() => new(Value); }
                [Step] public partial record Gen<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child
                        .Then(value => ForEach(new[] { value }, l => Same(l)))
                        .Map(x => x[0]);
                }
            }
            [Step] public partial record Read { private IStep<int> Execute() => Gen(Flow.Ok(5)).Map(x => x); }
            """);

        // act
        var run = test.Run();

        // assert
        await AssertRunsAsync(run, 5);
    }

    [Theory]
    [InlineData("T", "Value", "ForEach(new[] { 1 }, l => Same(Same(l)))", "Same(Same(l))")]
    [InlineData("ValueTask<T>", "new(Value)", "ForEach(new[] { 1 }, l => Same(Same(l)))", "Same(Same(l))")]
    public void Generate_Should_ReportAtTheCall_When_TheGenericArgumentHasNoTypeBeforeGeneration(
        string result,
        string value,
        string body,
        string call)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            using static SExtensions;
            public static partial class S
            {
                [Step] public partial record Same<T>(T Value) { private {{result}} Execute() => {{value}}; }
            }
            [Step] public partial record Read { private IStep<object> Execute() => {{body}}.Map(x => (object)x!); }
            """);

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM206", diagnostic.Id);
        Assert.Equal(
            call,
            diagnostic
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
    }

    [Theory]
    [InlineData("T", "Value")]
    [InlineData("ValueTask<T>", "new(Value)")]
    public async Task Generate_Should_InferTheTypeArgument_When_TheArgumentIsTheValueOfAnEarlierStep(
        string result,
        string value)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System.Threading.Tasks;
            using Foam;
            using static SExtensions;
            public static partial class S
            {
                [Step] public partial record Same<T>(T Value) { private {{result}} Execute() => {{value}}; }
            }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => Same(new[] { 5 }[0]).Then(l => Same(l)).Map(x => x);
            }
            """);

        // act
        var run = test.Run();

        // assert
        await AssertRunsAsync(run, 5);
    }

    // Validate reports FOAM312 unless one of its steps can fail.
    private const string CheckStep = """
        public record Refused;
        public static partial class S
        {
            [Step] public partial record Check(int Value) { private Result<int> Execute() => Value >= 0 ? Ok(Value) : Error(new Refused()); }
        }
        """;

    [Theory]
    [InlineData("ValueTask<T>", "new(Value)", "ForEach(new[] { 1 }, l => Same(Same(l)))", "Same(Same(l))")]
    [InlineData("ValueTask<T>", "new(Value)", "ParallelForEach(new[] { 1 }, l => Same(Same(l)))", "Same(Same(l))")]
    [InlineData("ValueTask<T>", "new(Value)", "ForEach(new[] { 1 }, l => Same(Same(l)))", "Same(Same(l))", true)]
    [InlineData(
        "ValueTask<T>",
        "new(Value)",
        "ParallelForEach(new[] { 1 }, l => Same(Same(l)))",
        "Same(Same(l))",
        true)]
    public async Task Analyze_Should_ReportAtTheCall_When_TheOwnerDeclaresTheSameTypeParameterName(
        string result,
        string value,
        string body,
        string call,
        bool grouped = false)
    {
        // arrange
        var same = $"[Step] public partial record Same<T>(T Value) {{ private {result} Execute() => {value}; }}";
        var leaves = grouped
            ? "public static partial class S {\n" + same + "\n}\n" + CheckStep
            : same
                + """

                    public record Refused;
                    [Step] public partial record Check(int Value) { private Result<int> Execute() => Value >= 0 ? Ok(Value) : Error(new Refused()); }
                    """;
        var test = new CompilationTest(
            $$"""
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            using static {{(grouped ? "SExtensions" : "Steps")}};
            {{leaves}}
            [Step] public partial record Gen<T>(IStep<T> Child)
            {
                private IStep<T> Execute() => Child.Then(kept => {{body}}.Map(_ => kept));
            }
            """);

        // act
        var run = test.Run();

        // assert
        if (grouped)
        {
            Assert.Empty(run.GeneratorDiagnostics);
        }

        var diagnostic = grouped ? Assert.Single(await run.AnalyzeAsync()) : Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM206", diagnostic.Id);
        Assert.Equal(
            grouped ? "Same" : call,
            diagnostic
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
        if (grouped)
        {
            Assert.Contains($"'{call}'", diagnostic.GetMessage(), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("ValueTask<T>", "new(Value)", "Child.Then(v => Same(v).Then(w => Same(w)))")]
    [InlineData("ValueTask<T>", "new(Value)", "Child.Then(v => Same(v).Then(w => Same(w!)))")]
    [InlineData("Task<T>", "Task.FromResult(Value)", "Child.Then(v => Same(v).Then(w => Same(w)))")]
    [InlineData(
        "ValueTask<T>",
        "new(Value)",
        "Child.Then(v => Validate(Same(v).Then(w => Same(w)), Check(0)).Map((a, _) => a))")]
    [InlineData(
        "ValueTask<T>",
        "new(Value)",
        "Child.Then(v => ParallelForEach(new[] { v }, n => Same(n)).Map(x => x[0]))")]
    public async Task Generate_Should_UseTheOwnerTypeParameter_When_TheArgumentHasThatType(
        string result,
        string value,
        string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            using static SExtensions;
            public static partial class S
            {
                [Step] public partial record Same<T>(T Value) { private {{result}} Execute() => {{value}}; }
            }
            {{CheckStep}}
            public static partial class S
            {
                [Step] public partial record Gen<T>(IStep<T> Child) { private IStep<T> Execute() => {{body}}; }
            }
            [Step] public partial record Read { private IStep<int> Execute() => Gen(Flow.Ok(5)).Map(x => x); }
            """);

        // act
        var run = test.Run();

        // assert
        await AssertRunsAsync(run, 5);
    }

    // The type argument is the int of the earlier value, not the type parameter that has the same name in the owner.
    [Theory]
    [InlineData("ValueTask<T>", "new(Value)", "Same(new[] { 1 }[0]).Then(l => Same(l)).Map(n => n == 1)")]
    [InlineData("Task<T>", "Task.FromResult(Value)", "Same(new[] { 1 }[0]).Then(l => Same(l)).Map(n => n == 1)")]
    [InlineData(
        "ValueTask<T>",
        "new(Value)",
        "Validate(Same(new[] { 1 }[0]).Then(l => Same(l)), Check(0)).Map((n, _) => n == 1)")]
    public async Task Generate_Should_InferTheTypeOfTheValue_When_TheOwnerDeclaresTheSameTypeParameterName(
        string result,
        string value,
        string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            using static SExtensions;
            public static partial class S
            {
                [Step] public partial record Same<T>(T Value) { private {{result}} Execute() => {{value}}; }
            }
            {{CheckStep}}
            public static partial class S
            {
                [Step] public partial record Gen<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child.Then(kept => {{body}}.Map(same => same ? kept : default!));
                }
            }
            [Step] public partial record Read { private IStep<int> Execute() => Gen(Flow.Ok(5)).Map(x => x); }
            """);

        // act
        var run = test.Run();

        // assert
        await AssertRunsAsync(run, 5);
    }

    private const string PairSteps =
        CheckStep
        + "\n"
        + """
            public static partial class S
            {
                [Step] public partial record Same<T>(T Value) { private T Execute() => Value; }
                [Step] public partial record Pick<T>(T Left, T Right) { private T Execute() => Right; }
                [Step] public partial record Later<T>(T Left, T Right) { private ValueTask<T> Execute() => new(Right); }
                [Step] public partial record Both<T>(T Left, T Right) { private List<T> Execute() => [Left, Right]; }
                [Step] public partial record Among<T>(T Left, T Right, List<T> Others) { private T Execute() => Left; }
            }
            """;

    [Theory]
    [InlineData("Same(1L).Then(l => Pick(l, 0))", "Pick(l, 0)")]
    [InlineData("Same(1L).Then(l => Pick(0, l))", "Pick(0, l)")]
    [InlineData("Same(1L).Then(l => Later(l, 0))", "Later(l, 0)")]
    [InlineData("Same(1L).Then(l => Both(Right: 0, Left: l))", "Both(Right: 0, Left: l)")]
    [InlineData("from a in Same(1L) from b in Pick(a, 0) select b", "Pick(a, 0)")]
    [InlineData("Same(1L).Then(l => Pick(l!, 0))", "Pick(l!, 0)")]
    [InlineData("Same(1L).Then(l => Pick(l + 1, 0))", "Pick(l + 1, 0)")]
    [InlineData("Same(1L).Then(l => Pick(l > 0 ? l : 2, 0))", "Pick(l > 0 ? l : 2, 0)")]
    [InlineData("from a in Same(1L) from b in Pick(a + 1, 0) select b", "Pick(a + 1, 0)")]
    [InlineData("Same(1L).Then(l => Validate(Pick(l, 0), Check(0)))", "Pick(l, 0)")]
    [InlineData("Validate(Check(0), Same(1L).Then(l => Pick(l, 0)))", "Pick(l, 0)")]
    [InlineData("Same(1L).Then(l => ParallelForEach(new[] { 1 }, n => Pick(l, n)))", "Pick(l, n)")]
    [InlineData("ParallelForEach(new[] { 1 }, n => Same(1L).Then(l => Pick(l, n)))", "Pick(l, n)")]
    public void Generate_Should_ReportAtTheCall_When_AnUntypedArgumentDoesNotConvertToTheInferredType(
        string body,
        string call)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            using static SExtensions;
            {{PairSteps}}
            [Step] public partial record Read { private IStep<object> Execute() => {{body}}.Map(x => (object)x); }
            """);

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM206", diagnostic.Id);
        Assert.Equal(
            call,
            diagnostic
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
    }

    [Theory]
    [InlineData("Same(2L).Then(l => Among(l, l, new List<int>()))")]
    [InlineData("Among(2L, 2L, new List<int>())")]
    [InlineData("ForEach(new[] { 1 }, l => Among(2L, 2L, new List<int> { l }))")]
    public void Generate_Should_LeaveTheErrorToTheCompiler_When_AnInvariantPositionDisagrees(string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            using static SExtensions;
            {{PairSteps}}
            [Step] public partial record Read { private IStep<object> Execute() => {{body}}.Map(x => (object)x); }
            """);

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var errors = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.NotEmpty(errors);
        Assert.All(errors, static error => Assert.Equal("CS0411", error.Id));
    }

    [Theory]
    [InlineData("Same(5).Then(l => Pick(0L, l)).Map(x => (int)x)")]
    [InlineData("Same(5L).Then(l => Pick(0L, l)).Map(x => (int)x)")]
    [InlineData("Same(5).Then(l => Later(0, l))")]
    [InlineData("Same(5L).Then(l => Among(l, 0, new List<long>())).Map(x => (int)x)")]
    [InlineData("from a in Same(5) from b in Pick(0L, a) select (int)b")]
    [InlineData("Same(5).Then(l => Pick(0L, l + 1)).Map(x => (int)x - 1)")]
    [InlineData("Same(5).Then(l => Pick((System.Func<int, long>)(v => v), (int v) => l)).Map(x => (int)x(0))")]
    [InlineData("Same(5).Then(l => Validate(Pick(0L, l), Check(0))).Map((a, b) => (int)a + b)")]
    [InlineData("Same(new[] { 5 }).Then(items => ParallelForEach(items, item => Pick(0L, item))).Map(x => (int)x[0])")]
    public async Task Generate_Should_KeepTheInferredType_When_TheUntypedArgumentConvertsToIt(string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            using static SExtensions;
            {{PairSteps}}
            [Step] public partial record Read { private IStep<int> Execute() => {{body}}; }
            """);

        // act
        var run = test.Run();

        // assert
        await AssertRunsAsync(run, 5);
    }

    [Theory]
    [InlineData("ForEach(Names, n => Same(n)).Map(x => x[0]?.Length ?? 0)")]
    [InlineData("ForEach(Names, (string? n) => Same(n)).Map(x => x[0]?.Length ?? 0)")]
    [InlineData("ForEach(Names, n => Flow.Ok(n).Then(v => Same(v))).Map(x => x[0]?.Length ?? 0)")]
    [InlineData("ForEach(Names, n => Pick(n, \"abcde\")).Map(x => 5)")]
    [InlineData("ForEach(Names, n => Both(n, \"abcde\")).Map(x => x[0].Count + 3)")]
    [InlineData("Pick(Maybe, \"abcde\").Map(x => x?.Length ?? 0)")]
    [InlineData("Pick(\"abcde\", null).Map(x => 5)")]
    [InlineData("WhenAll(Pick(Maybe, \"abcde\"), Same(\"abcde\")).Map(x => x.Item2.Length)")]
    [InlineData("ParallelForEach(Names, n => Same(n)).Map(x => x[0]?.Length ?? 0)")]
    [InlineData("ParallelForEach(Names, n => Pick(n, \"abcde\")).Map(x => 5)")]
    [InlineData("ParallelForEach(Names, n => Both(n, \"abcde\")).Map(x => x[0].Count + 3)")]
    [InlineData("Validate(Pick(Maybe, \"abcde\"), Check(5)).Map((_, b) => b)")]
    [InlineData("Validate(Pick(\"abcde\", null), Same(Maybe), Check(0)).Map((_, b, c) => (b?.Length ?? 0) + c)")]
    [InlineData("ForEach(Names, n => Validate(Same(n), Pick(n, \"abcde\"), Check(0))).Map(x => 5)")]
    public async Task Generate_Should_CompileWithoutWarnings_When_AGenericStepTakesANullableArgument(string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            using static SExtensions;
            {{PairSteps}}
            [Step] public partial record Read
            {
                private static readonly string?[] Names = ["abcde"];
                private static readonly string? Maybe = Names[0];
                private IStep<int> Execute() => {{body}};
            }
            """);

        // act
        var run = test.Run();

        // assert
        await AssertRunsAsync(run, 5);
    }

    [Theory]
    [InlineData("Same(Items[0]).Then(_ => Child)")]
    [InlineData("ForEach(Items, n => Same(n)).Then(_ => Child)")]
    public async Task Generate_Should_CompileWithoutWarnings_When_AGenericOwnerPassesItsTypeParameter(string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            using static SExtensions;
            {{PairSteps}}
            public static partial class S
            {
                [Step] public partial record Gen<T>(IStep<T> Child, T[] Items) { private IStep<T> Execute() => {{body}}; }
            }
            [Step] public partial record Read { private IStep<int> Execute() => Gen(Flow.Ok(5), new[] { 1 }).Map(x => x); }
            """);

        // act
        var run = test.Run();

        // assert
        await AssertRunsAsync(run, 5);
    }

    [Fact]
    public async Task Generate_Should_SubstituteTheResult_When_OnlyTheComputedChildProvidesAType()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            public static partial class S
            {
                [Step] public partial record A(int Value) { private int Execute() => Value; }
                [Step] public partial record Gen<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child.Map(value => (value, 1)).Map(pair => pair.value);
                }
            }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => S.Gen(S.A(5).Map(v => v.ToString())).Map(x => x.Length + 5);
            }
            """);

        // act
        var run = test.Run();

        // assert
        await AssertRunsAsync(run, 6);
    }

    [Fact]
    public async Task Generate_Should_SubstituteTheResult_When_AWrapperReceivesAGenericComposition()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            public static partial class S
            {
                [Step] public partial record A(int X) { private int Execute() => X; }
                [Step] public partial record Gen<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child.Map(value => (value, 1)).Map(pair => pair.value);
                }
                [Step] public partial record W<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
            }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => S.W(S.Gen(S.A(5))).Map(x => x + 1);
            }
            """);

        // act
        var run = test.Run();

        // assert
        await AssertRunsAsync(run, 6);
    }

    [Fact]
    public async Task Generate_Should_KeepTheNullableResult_When_ACompositionHasAnExplicitTypeArgument()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            public static partial class S
            {
                [Step] public partial record Gen<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child.Map(value => (value, 1)).Map(pair => pair.value);
                }
            }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => S.Gen<string?>(Flow.Ok<string?>(null)).Map(text => text?.Length ?? 1);
            }
            """);

        // act
        var run = test.Run();

        // assert
        await AssertRunsAsync(run, 1);
        Assert.Contains("ParameterNode<global::System.String?> Variable_text", run.GetSource("Foam.PlanNodes.Read.0"));
    }

    public static TheoryData<string, string> WrappedResilienceCalls
        => new MatrixTheoryData<string, string>(
            [
                "Boxed(Later(2){wrap}).Map(a => a + 3)",
                "Validate(Boxed(Later(2){wrap}), Later(3)).Map((a, b) => a + b)",
                "WhenAll(Boxed(Later(2){wrap}), Later(3)).Map((a, b) => a + b)",
                "ForEach(new[] { 2, 3 }, l => Boxed(Later(l){wrap})).Map(x => x[0] + x[1])",
                "ParallelForEach(new[] { 2, 3 }, l => Boxed(Later(l){wrap})).Map(x => x[0] + x[1])",
                "Ok(2).Then(l => Boxed(Later(l){wrap})).Map(a => a + 3)",
                "from a in Boxed(Later(2){wrap}) from b in Later(3) select a + b"
            ],
            [".Retry(On<Busy>(Recurs(1)))", ".Timeout(TimeSpan.FromMinutes(1))"]);

    public static TheoryData<string, string> RewrappedResilienceCalls
        => new MatrixTheoryData<string, string>(
            [
                "Boxed(Later(5){wrap}).Retry(On<Busy>(Recurs(1)))",
                "Boxed(Later(5){wrap}).Timeout(TimeSpan.FromMinutes(1))",
                "Boxed(Later(2){wrap}).Retry(On<Busy>(Recurs(1))).Map(a => a + 3)",
                "Boxed(Later(5){wrap}).Boxed().Retry(On<Busy>(Recurs(1)))",
                "Boxed(Boxed(Later(5){wrap}).Retry(On<Busy>(Recurs(1))))",
                "Keep(Later(5){wrap}, \"other\").Retry(On<Busy>(Recurs(1)))",
                "Validate(Boxed(Later(2){wrap}).Retry(On<Busy>(Recurs(1))), Later(3)).Map((a, b) => a + b)",
                "WhenAll(Boxed(Later(2){wrap}).Retry(On<Busy>(Recurs(1))), Later(3)).Map((a, b) => a + b)",
                "ForEach(new[] { 2, 3 }, l => Boxed(Later(l){wrap}).Retry(On<Busy>(Recurs(1)))).Map(x => x[0] + x[1])",
                "ParallelForEach(new[] { 2, 3 }, l => Boxed(Later(l){wrap}).Retry(On<Busy>(Recurs(1)))).Map(x => x[0] + x[1])",
                "Ok(5).Then(l => Boxed(Later(l){wrap}).Retry(On<Busy>(Recurs(1))))",
                "from a in Boxed(Later(2){wrap}).Retry(On<Busy>(Recurs(1))) from b in Later(3) select a + b"
            ],
            [".Retry(On<Busy>(Recurs(1)))", ".Timeout(TimeSpan.FromMinutes(1))"]);

    [Theory]
    [MemberData(nameof(WrappedResilienceCalls))]
    [MemberData(nameof(RewrappedResilienceCalls))]
    public async Task Generate_Should_UseTheStepResult_When_AGenericWrapperReceivesAResilienceWrapper(
        string body,
        string wrap)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System;
            using System.Threading.Tasks;
            using Foam;
            using Foam.Resilience;
            using static Foam.Flow;
            using static Foam.Resilience.Schedule;
            using static SExtensions;
            public sealed record Busy;
            public static partial class S
            {
                [Step] public partial record Later(int Value)
                {
                    private async Task<Result<int>> Execute()
                    {
                        await Task.Yield();
                        return Value > 0 ? Ok(Value) : Error(new Busy());
                    }
                }
                [Step] public partial record Boxed<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child.Map(v => (v, 1)).Map(p => p.v);
                }
                [Step] public partial record Keep<T, U>(IStep<T> Child, U Other)
                {
                    private IStep<T> Execute() => Child.Map(v => v);
                }
            }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => {{body.Replace("{wrap}", wrap, StringComparison.Ordinal)}};
            }
            """,
            withResilience: true);

        // act
        var run = test.Run();

        // assert
        await AssertRunsAsync(run, 5);
    }

    internal static async Task AssertRunsAsync(RunResult run, int expected, byte[]? payload = null)
    {
        run.AssertValid();
        using var image = new MemoryStream();
        var emit = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(emit.Diagnostics.Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        Assert.True(emit.Success);
        image.Position = 0;
        var context = new AssemblyLoadContext("generic composition", isCollectible: true);
        try
        {
            if (payload is not null)
            {
                using var library = new MemoryStream(payload);
                context.LoadFromStream(library);
            }

            var assembly = context.LoadFromStream(image);
            var read = assembly.GetType("Read", throwOnError: true)!;
            var check = typeof(GenericCompositionTests).GetMethod(nameof(RunAsync), BindingFlags.NonPublic | BindingFlags.Static)!;
            var results = await (Task<Result<int>[]>)check.MakeGenericMethod(read).Invoke(null, null)!;
            Assert.All(results, result =>
            {
                Assert.True(result.IsOk);
                Assert.Equal(expected, result.Value);
            });
        }
        finally
        {
            context.Unload();
        }
    }

    private static async Task<Result<int>[]> RunAsync<TRoot>() where TRoot : IStep<int>, new()
    {
        var type = typeof(TRoot);
        var plan = (Plan<TRoot, int>)type.GetProperty("Plan", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        Assert.True(plan.Root.HasCompiledMethod);
        var walked = plan.WithoutCompiledMethods();
        Assert.False(walked.Root.HasCompiledMethod);
        var body = (IStep<int>)type.GetMethod("Execute", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(new TRoot(), null)!;
        return
        [
            await TestExecutor.ExecuteAsync(body),
            await TestExecutor.ExecuteAsync(new TRoot()),
            await StepRuntime.Default.RunAsync(plan, new TRoot(), default),
            await StepRuntime.Default.RunAsync(walked, new TRoot(), default)
        ];
    }
}
