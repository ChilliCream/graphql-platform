using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Foam.Analyzers.Tests;

public sealed class QuerySelectionTests
{
    private const string Library = """
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;
        namespace Library;

        public sealed class Ready;
        public sealed record Missing(int Id);
        public sealed record Denied(int Id);
        public sealed record Box(int Id)
        {
            public S.Free Free => new(Id);
            public S.Work Work => new(Id);
        }

        public static class Journal
        {
            public static string Trace { get; set; } = "";
            public static readonly Result<int> Stored = Ok(1);
            public static Result<int> Read(int value) => Ok(value);

            public static T Add<T>(string label, T value)
            {
                Trace += label + " ";
                return value;
            }
        }

        public static partial class S
        {
            [Step] public sealed partial record Start(int Value)
            {
                private int Execute() => Journal.Add("start" + Value, Value);
            }
            [Step] public sealed partial record Check([Ensures<Ready>] int Value)
            {
                private static bool IsReady([Proves<Ready>] int value) => Journal.Add("check" + value, value > 0);
                private IStep<Unit> Execute() => IsReady(Value) ? Ok() : Error(new Denied(Value));
            }
            [Step] public sealed partial record Work([Requires<Ready>] int Value)
            {
                private int Execute() => Journal.Add("work" + Value, Value);
            }
            [Step] public sealed partial record Free(int Value)
            {
                private int Execute() => Journal.Add("free" + Value, Value);
            }
            [Step] public sealed partial record GetBox(int Id)
            {
                private Box Execute() => Journal.Add("box" + Id, new Box(Id));
            }
            [Step] public sealed partial record Pass<T>(IStep<T> Child)
            {
                private IStep<T> Execute() => Child;
            }
            [Step] public sealed partial record Refuse(int Id)
            {
                private Result<int> Execute() => Error(Journal.Add("refuse" + Id, new Missing(Id)));
            }
            [Step] public sealed partial record RunObject(object Value)
            {
                private async ValueTask<int> Execute(StepContext context) => (await context.InvokeAsync((IStep<int>)Value)).Value;
            }
            [Step] public sealed partial record Call(System.Func<int, IStep<int>> Make)
            {
                private async ValueTask<int> Execute(StepContext context) => (await context.InvokeAsync(Make(7))).Value;
            }
        }
        """;

    private const string LateStep = """
        using Foam;
        using Library;
        using System.Threading.Tasks;
        namespace App;

        internal sealed partial record Late : IStep<int>
        {
            private static readonly Plan<Late, int> s_plan = new(
                PlanNode.LeafAsync<Late, int>(
                    static (ref step, _) => new ValueTask<Result<int>>(Flow.Ok(Journal.Add("late" + step.Value, step.Value))),
                    CallContract.Empty,
                    []));

            IPlan<int> IStep<int>.Plan => s_plan;
        }
        """;

    private const string Checked = "from x in Start(7) where Check(x)";
    private const string FailedCheck = "from x in Start(0) where Check(x)";
    private const string TwoSources = Checked + " from y in Start(x)";
    private const string Unchecked = "from x in Start(7)";
    private const string Box = "from b in GetBox(7)";
    private const string MixedChecked = "from x in Begin(7) where Check(x)";
    private const string MixedUnchecked = "from x in Begin(7)";
    private const string Ignore = "({0}).Map(q => 1)";
    private const string Run = "({0}).Then(q => RunObject(q))";
    private const string Worked = "7 | start7 check7 work7";
    private const string RanChecked = "1 | start7 check7 work7";
    private const string Indirect = "FOAM214";
    private const string Unproved = "FOAM401";
    private const string Data = "FOAM205";
    private const string RunningSelect = "Select:next";
    private const string RunningSelectMany = "SelectMany:next";

    private static readonly Lazy<byte[]> s_library = new(() =>
    {
        var library = new CompilationTest(Library, "Library").Run();
        library.AssertValid();
        using var buffer = new MemoryStream();
        Assert.True(library.Output.Emit(buffer).Success);
        return buffer.ToArray();
    });

    [Theory]
    [InlineData(Checked, "Work(x)", "{0}", Worked, Worked)]
    [InlineData(TwoSources, "Work(x)", "{0}", "7 | start7 check7 start7 work7", "7 | start7 check7 start7 work7")]
    [InlineData(
        FailedCheck,
        "Work(x)",
        "{0}",
        "Denied { Id = 0 } | start0 check0",
        "Denied { Id = 0 } | start0 check0")]
    [InlineData(Checked, "Flag ? Work(x) : Work(x)", "{0}", Worked, Worked)]
    [InlineData(Checked, "Flag switch { true => Work(x), _ => Work(x) }", "{0}", Worked, Worked)]
    [InlineData(Checked, "Ok(x).Then(v => Work(v))", Ignore, RanChecked, RanChecked)]
    [InlineData(Checked, "Work(x).Pass()", "{0}", Worked, Worked)]
    [InlineData(Checked, "Work(x)!", "{0}", Worked, Worked)]
    [InlineData(Checked, "Work(x)!.Map(v => v)", "{0}", Worked, Worked)]
    [InlineData(
        Checked,
        "WhenAll(Work(x), Start(1)).Map(_ => 1)",
        "{0}",
        "1 | start7 check7 work7 start1",
        "1 | start7 check7 work7 start1")]
    [InlineData(Checked, "Using(Ok(new MemoryStream()), _ => Work(x))", "{0}", Worked, Worked)]
    [InlineData(Checked, "Provide(Work(x), new object())", "{0}", Worked, Worked)]
    [InlineData(Checked, "ForEach(new[] { 1 }, _ => Work(x))", Ignore, RanChecked, RanChecked)]
    [InlineData(
        Unchecked,
        "Refuse(x)",
        "{0}",
        "Missing { Id = 7 } | start7 refuse7",
        "Missing { Id = 7 } | start7 refuse7")]
    [InlineData(Unchecked, "Ok(x).Then(v => Work(v))", Run, Unproved, Unproved)]
    [InlineData(MixedUnchecked, "Ok(x).Then(v => Work(v))", Run, Unproved, Unproved)]
    [InlineData(MixedChecked, "Ok(x).Then(v => Work(v))", Ignore, RanChecked, RanChecked)]
    [InlineData(MixedChecked, "ForEach(new[] { 1 }, _ => Work(x))", Ignore, RanChecked, RanChecked)]
    [InlineData(Box, "b.Free", Ignore, Indirect, "1 | box7 free7")]
    [InlineData(Box, "b.Free", "({0}).Then(_ => Start(1))", Indirect, "1 | box7 free7 start1")]
    [InlineData(Box, "b.Work", Run, Indirect, Unproved)]
    [InlineData(Box, "b.Work", "Start(1).Do(_ => {0})", Indirect, Unproved)]
    [InlineData(Box, "b.Free", "WhenAll(Start(1), {0}).Map(_ => 1)", Indirect, "1 | start1 box7 free7")]
    [InlineData(Box, "b.Free", "ForEach(new[] { 1 }, _ => {0}).Map(_ => 1)", Indirect, "1 | box7 free7")]
    [InlineData(Box, "b.Free", "Using(Ok(new MemoryStream()), _ => {0}).Map(_ => 1)", Indirect, "1 | box7 free7")]
    [InlineData(Box, "b.Free", "Refuse(1).OrElse(_ => ({0}).Map(q => 1))", Indirect, "1 | refuse1 box7 free7")]
    [InlineData(Unchecked, "Ok(x)", Ignore, Data, Data, "1 | start7", RunningSelect)]
    [InlineData(Unchecked, "Journal.Stored", Ignore, Data, Data, "1 | start7", RunningSelect)]
    [InlineData(Unchecked, "Flag ? Journal.Stored : Journal.Stored", Ignore, Data, Data, "1 | start7", RunningSelect)]
    [InlineData(Unchecked, "Flag ? Ok(x) : Ok(1)", Ignore, "1 | start7", "1 | start7", null, RunningSelect)]
    [InlineData(Unchecked, "x == 7 ? Ok(x) : Free(x)", "{0}", "7 | start7", "7 | start7", null, RunningSelect)]
    [InlineData(
        Unchecked,
        "x != 7 ? Ok(1) : Free(x)",
        "{0}",
        "7 | start7 free7",
        "7 | start7 free7",
        null,
        RunningSelect,
        false)]
    [InlineData(
        Unchecked,
        "x switch { 0 => Free(x), 7 => Ok(x), _ => Error(new Missing(x)) }",
        "{0}",
        "7 | start7",
        "7 | start7",
        null,
        RunningSelect)]
    [InlineData(
        Unchecked,
        "x switch { 0 => Ok(x), _ => Error(new Missing(x)) }",
        "{0}",
        "Missing { Id = 7 } | start7",
        "Missing { Id = 7 } | start7",
        null,
        RunningSelect)]
    [InlineData(Unchecked, "Ok(Free(x))", "{0}", "7 | start7 free7", "7 | start7 free7", null, RunningSelect, false)]
    [InlineData(Checked, "Ok(Work(x))", "{0}", Worked, Worked, null, RunningSelect, false)]
    [InlineData(Unchecked, "Ok(Work(x))", "{0}", Unproved, Unproved, null, RunningSelect, false)]
    [InlineData(
        Checked,
        "x switch { 7 => Ok(Work(x)), _ => Error(new Missing(x)) }",
        "{0}",
        Worked,
        Worked,
        null,
        RunningSelect,
        false)]
    [InlineData(
        Unchecked,
        "x switch { 7 => Ok(Work(x)), _ => Error(new Missing(x)) }",
        "{0}",
        Unproved,
        Unproved,
        null,
        RunningSelect,
        false)]
    [InlineData(Checked, "Flag ? Work(x) : Ok(1)", "{0}", Worked, Worked, null, RunningSelect, false)]
    [InlineData(Unchecked, "Flag ? Work(x) : Ok(1)", "{0}", Unproved, Unproved, null, RunningSelect, false)]
    [InlineData(
        Checked,
        "Flag ? (x switch { 7 => Work(x), 0 => Ok(x), _ => Error(new Missing(x)) }) : Ok(1)",
        "{0}",
        Worked,
        Worked,
        null,
        RunningSelect,
        false)]
    [InlineData(
        Unchecked,
        "Flag ? (x switch { 7 => Work(x), 0 => Ok(x), _ => Error(new Missing(x)) }) : Ok(1)",
        "{0}",
        Unproved,
        Unproved,
        null,
        RunningSelect,
        false)]
    [InlineData(
        TwoSources,
        "Flag ? Ok(Work(x)) : Error(new Missing(y))",
        "{0}",
        "7 | start7 check7 start7 work7",
        "7 | start7 check7 start7 work7",
        null,
        RunningSelectMany,
        false)]
    [InlineData(
        Unchecked,
        "x switch { 7 => Ok(Free(x)), 0 => Free(x), _ => Error(new Missing(x)) }",
        "{0}",
        "7 | start7 free7",
        "7 | start7 free7",
        null,
        RunningSelect,
        false)]
    public async Task Run_Should_AgreeWithFrom_When_SelectCanReturnAStep(
        string prefix,
        string expression,
        string frame,
        string local,
        string referenced,
        string? expectedFrom = null,
        string? selector = null,
        bool executePlain = true)
    {
        // arrange
        var projected = frame.Replace("{0}", $"{prefix} select {expression}", StringComparison.Ordinal);
        var bound = frame.Replace("{0}", $"{prefix} from r in {expression} select r", StringComparison.Ordinal);

        // act
        var localSelect = await ObserveAsync(
            projected,
            useReference: false,
            local,
            selector: selector,
            executePlain: executePlain);
        var localFrom = await ObserveAsync(
            bound,
            useReference: false,
            expectedFrom ?? local,
            executePlain: executePlain);
        var referenceSelect = await ObserveAsync(
            projected,
            useReference: true,
            referenced,
            selector: selector,
            executePlain: executePlain);
        var referenceFrom = await ObserveAsync(
            bound,
            useReference: true,
            expectedFrom ?? referenced,
            executePlain: executePlain);

        // assert
        Assert.Equal(
            (local, expectedFrom ?? local, referenced, expectedFrom ?? referenced),
            (localSelect, localFrom, referenceSelect, referenceFrom));
    }

    [Theory]
    [InlineData("RunObject({0})", "Free(x)", "7 | start7 free7")]
    [InlineData("Call(v => {0})", "Free(x)", "7 | start7 free7")]
    [InlineData("RunObject({0})", "Work(x)", Data)]
    [InlineData("RunObject({0})", "Flag ? Ok(x) : Error(new Missing(x))", "7 | start7")]
    [InlineData("Call(v => {0})", "x switch { 0 => Error(new Missing(x)), _ => Ok(x) }", "7 | start7")]
    [InlineData("RunObject({0})", "Ok(Free(x))", Data)]
    [InlineData("RunObject({0})", "Flag ? Free(x) : Ok(1)", Data)]
    public async Task Run_Should_AgreeWithFrom_When_TheQueryIsAnInputValue(
        string frame,
        string expression,
        string expected)
    {
        foreach (var (prefix, useReference) in new[] { (Unchecked, false), (Unchecked, true), (MixedUnchecked, true) })
        {
            // arrange
            var projected = frame.Replace("{0}", $"{prefix} select {expression}", StringComparison.Ordinal);
            var bound = frame.Replace("{0}", $"{prefix} from r in {expression} select r", StringComparison.Ordinal);

            // act
            var from = await ObserveAsync(bound, useReference, expected);
            var select = await ObserveAsync(projected, useReference, expected);

            // assert
            Assert.Equal((expected, expected), (from, select));
        }
    }

    [Theory]
    [InlineData(Ignore, Indirect)]
    [InlineData("RunObject({0})", "7 | start7 late7")]
    [InlineData("WhenAll(Start(1), {0}).Map(_ => 1)", Indirect)]
    [InlineData("Using(Ok(new MemoryStream()), _ => {0}).Map(_ => 1)", Indirect)]
    [InlineData("ForEach(new[] { 1 }, _ => {0}).Map(_ => 1)", Indirect)]
    [InlineData("Pass({0}).Map(_ => 1)", "FOAM206, FOAM214")]
    [InlineData("WhenAll(RunObject({0}), {0}).Map(_ => 1)", Indirect)]
    [InlineData(Ignore, Indirect, "Flag ? new Late(x) : new Late(x + 1)")]
    [InlineData("RunObject({0})", "7 | start7 late7", "Flag ? new Late(x) : new Late(x + 1)")]
    public async Task Analyze_Should_DistinguishCopiedQueries_When_SelectBindsOnlyAfterGeneration(
        string frame,
        string expected,
        string expression = "new Late(x)")
    {
        // arrange
        var body = frame.Replace("{0}", $"{Unchecked} select {expression}", StringComparison.Ordinal);

        // act
        var actual = await ObserveAsync(body, useReference: false, expected, addLateStep: true);

        // assert
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("Error(new Missing(x))", "Select:project", Data)]
    [InlineData("Journal.Read(x)", RunningSelect, "FOAM205, FOAM206")]
    [InlineData("Flag ? Journal.Read(x) : Journal.Stored", RunningSelect, "FOAM205, FOAM206")]
    public async Task Analyze_Should_RejectAValue_When_SelectDoesNotHoldARunnableResult(
        string expression,
        string selector,
        string expected)
    {
        // arrange
        var body = Ignore.Replace("{0}", $"{Unchecked} select {expression}", StringComparison.Ordinal);

        // act
        var result = await ObserveAsync(body, useReference: false, expected, selector: selector);

        // assert
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("Flag ? Start(1) : Free(2)")]
    [InlineData("Flag switch { true => Start(1), _ => Free(2) }")]
    [InlineData("(Flag ? Start(1) : Free(2))!")]
    [InlineData("[Start(1)]")]
    [InlineData("new(1)", false, false)]
    [InlineData("new(1)", true)]
    public async Task Run_Should_KeepOtherGeneratedSteps_When_ATypedFromSourceDoesNotBind(
        string source,
        bool first = false,
        bool analyze = true)
    {
        // arrange
        var prefix = first ? "" : "from p in Start(7) ";
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Library.SExtensions;

            namespace App;

            public static partial class S
            {
                [Step] public sealed partial record Other
                {
                    private int Execute() => 13;
                }
            }

            [Step] public sealed partial record Job(bool Flag)
            {
                private IStep<int> Execute() => {{prefix}}from int q in {{source}} select q;
            }
            """,
            reference: MetadataReference.CreateFromImage(s_library.Value));

        // act
        var token = TestContext.Current.CancellationToken;
        var tree = test.Compilation.SyntaxTrees.Single();
        var driver = CSharpGeneratorDriver
            .Create([new FoamGenerator().AsSourceGenerator()], parseOptions: (CSharpParseOptions)tree.Options)
            .RunGeneratorsAndUpdateCompilation(test.Compilation, out var output, out _, token);

        // assert
        Assert.Null(driver.GetRunResult().Results.Single().Exception);
        Assert.Single(output.GetTypeByMetadataName("App.SExtensions")!.GetMembers("Other"));
        var clause = Assert.Single(
            tree.GetRoot(token).DescendantNodes().OfType<FromClauseSyntax>(),
            from => from.Type is not null);
        Assert.Equal(
            first ? TypeKind.Error : (TypeKind?)null,
            output.GetSemanticModel(tree).GetTypeInfo(clause.Expression, token).Type?.TypeKind);
        // Roslyn's own diagnostics throw for target-typed new in the second from, before calling analyzers.
        if (analyze)
        {
            var issues = await output.WithAnalyzers(FoamAnalyzerSet.All).GetAnalyzerDiagnosticsAsync(token);
            Assert.All(issues, issue => Assert.False(issue.Id is "AD0001" or "AD0002", issue.ToString()));
        }
    }

    private const string InvalidSource = "Flag ? Start(1) : Free(2)";
    private const string InvalidTail = " from int y in " + InvalidSource + " select y";
    private const string CountQuery = "(from int a in new[] { 1 } from int y in ";
    private const string InferredCountQuery = "(from int a in new[] { 1 } from y in ";
    private const string LateConversion = "true ? new Left() : new Right()";
    private const string CastConversion = "(Right)(" + LateConversion + ")";
    private const string FactorySource = "true ? new[] { Give<int>(1).Value, Give<int>(2).Value } : new[] { 3 }";
    private const string StepSource = "Flag ? new[] { p } : new[] { 3 }";

    [Theory]
    [InlineData("from p in Refuse(7).MapError(e => new Taken())" + InvalidTail, InvalidSource)]
    [InlineData("from p in Refuse(7).OrElse(e => e switch { Missing => Start(5) })" + InvalidTail, InvalidSource)]
    [InlineData("from p in Start(7).Map(v => (object)v).Map(o => (int)o)" + InvalidTail, InvalidSource)]
    [InlineData("from p in ForEach(new[] { 7 }, x => Start(x)).Map(x => x[0])" + InvalidTail, InvalidSource)]
    [InlineData(
        "Start(7).Map(v => MakePoint(v)).Map(t => t is (7, _) ? "
            + CountQuery
            + "Flag ? new List<int> { 1 } : new[] { 2 } select y).Count() : 0)",
        "Flag ? new List<int> { 1 } : new[] { 2 }")]
    [InlineData(
        "from p in Refuse(7).OrElse(e => e switch { Missing => Start(5), _ => Start(6) })" + InvalidTail,
        InvalidSource)]
    [InlineData(
        "from p in GetBox(7).Map(v => v is { Id: var n } ? n : 0) from int y in new(1) select y",
        "new(1)",
        null,
        false)]
    [InlineData("Ok<int>(" + CountQuery + LateConversion + " select 5).Count())", LateConversion, null, true, true)]
    [InlineData("Ok<int>(" + InferredCountQuery + LateConversion + " select 5).Count())", null, "2 |", true, true)]
    [InlineData("Ok<int>(" + CountQuery + CastConversion + " select 5).Count())", null, "2 |", true, true)]
    [InlineData(
        "TryRead(7).MapError(e => new Taken()).Map(p => p + " + CountQuery + LateConversion + " select 5).Count())",
        LateConversion,
        null,
        true,
        true)]
    [InlineData(
        "TryRead(7).MapError(e => new Taken()).Map(p => p + " + CountQuery + CastConversion + " select 5).Count())",
        null,
        "9 |",
        true,
        true)]
    [InlineData(
        "Ok<int>("
            + CountQuery
            + LateConversion
            + " select 5).Count() + "
            + CountQuery
            + "false ? new Left() : new Right() select 5).Count())",
        LateConversion,
        null,
        true,
        true)]
    [InlineData("Ok<int>(" + CountQuery + FactorySource + " select 5).Count())", FactorySource)]
    [InlineData("Ok<int>(" + InferredCountQuery + FactorySource + " select 5).Count())", null, "2 |")]
    [InlineData("Ok<int>(" + CountQuery + "(int[])(" + FactorySource + ") select 5).Count())", null, "2 |")]
    [InlineData("ReadNumber(7).Map(p => " + CountQuery + StepSource + " select a + y).Single())", StepSource)]
    [InlineData("ReadNumber(7).Map(p => " + InferredCountQuery + StepSource + " select a + y).Single())", null, "8 |")]
    [InlineData(
        "ReadNumber(7).Map(p => " + CountQuery + "(int[])(" + StepSource + ") select a + y).Single())",
        null,
        "8 |")]
    public async Task Run_Should_RejectOnlyTheComposition_When_ATypedFromSourceHasNoType(
        string body,
        string? source = null,
        string? expected = null,
        bool analyze = true,
        bool late = false)
    {
        // arrange
        var image = s_library.Value;
        var test = new CompilationTest(
            $$"""
            using System.Collections.Generic;
            using System.Linq;
            using Foam;
            using Library;
            using static App.SExtensions;
            using static Foam.Flow;
            using static Library.SExtensions;

            namespace App;

            public sealed record Taken;
            public readonly record struct Point(int X, int Y);
            public sealed class Left : List<int> { }
            public sealed partial class Right : List<int> { }

            public static partial class S
            {
                [Step] public sealed partial record Give<T>(T Value)
                {
                    private T Execute() => Value;
                }
                [Step] public sealed partial record ReadNumber(int Value)
                {
                    private int Execute() => Value;
                }
                [Step] public sealed partial record TryRead(int Id)
                {
                    private Result<int> Execute() => Id > 0 ? Ok(Id) : Error(new Missing(Id));
                }
                [Step] public sealed partial record Other
                {
                    private int Execute() => 13;
                }
            }
            [Step] public sealed partial record Job(bool Flag)
            {
                private static Point MakePoint(int value) => new(value, 2);
                private IStep<int> Execute() => {{body}};
            }
            """,
            reference: MetadataReference.CreateFromImage(image));

        // act
        var token = TestContext.Current.CancellationToken;
        var tree = test.Compilation.SyntaxTrees.Single();
        var generators = late
            ? new[] { new FoamGenerator().AsSourceGenerator(), new LateConversionGenerator().AsSourceGenerator() }
            : [new FoamGenerator().AsSourceGenerator()];
        var driver = CSharpGeneratorDriver
            .Create(generators, parseOptions: (CSharpParseOptions)tree.Options)
            .RunGeneratorsAndUpdateCompilation(test.Compilation, out var output, out var generationIssues, token);
        // With new(1), Roslyn's own compiler diagnostics throw before analyzer callbacks.
        var issues = analyze ? await output.WithAnalyzers(FoamAnalyzerSet.All).GetAnalyzerDiagnosticsAsync(token) : [];

        // assert
        Assert.All(driver.GetRunResult().Results, result => Assert.Null(result.Exception));
        Assert.Single(output.GetTypeByMetadataName("App.SExtensions")!.GetMembers("Other"));
        Assert.DoesNotContain(issues, issue => issue.Id is "AD0001" or "AD0002");
        var foamIssues = generationIssues
            .Concat(issues)
            .Where(issue => issue.Id.StartsWith("FOAM", StringComparison.Ordinal));
        if (source is not null)
        {
            var diagnostic = Assert.Single(foamIssues);
            Assert.Equal("FOAM201", diagnostic.Id);
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Equal(source, tree.GetText(token).ToString(diagnostic.Location.SourceSpan));
            Assert.Contains($"cannot compose '{source}'.", diagnostic.GetMessage(), StringComparison.Ordinal);
            Assert.Contains(
                "C# finds no type for the source of 'from int y' yet.",
                diagnostic.GetMessage(),
                StringComparison.Ordinal);
            Assert.Contains(
                "Write 'from y in ...' without the type, or cast the whole source to its type.",
                diagnostic.GetMessage(),
                StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(foamIssues);
            Assert.Equal(expected, (await ExecuteAsync(output, image, executePlain: false)).TrimEnd());
        }
    }

    private sealed class LateConversionGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
            => context.RegisterSourceOutput(
                context.CompilationProvider,
                static (production, _) =>
                    production.AddSource(
                        "Right.g.cs",
                        """
                        namespace App;

                        public sealed partial class Right
                        {
                            public static implicit operator Right(Left _) => new() { 1, 2 };
                        }
                        """));
    }

    private const string Text = "Flag ? p.Id.ToString().ToCharArray() : p.Id.ToString().ToLower().ToCharArray()";
    private const string TextQuery = "(from char y in " + Text + " select y).Count()";
    private const string LateQuery = "(from int y in Flag ? LateValues.A(p.Id) : LateValues.B(p.Id) select y).Single()";

    public static MatrixTheoryData<(string Body, string Expected, bool Late), bool> TypedFromDataRows
        => new(
            [
                ($"GetBox(7).Map(p => {TextQuery})", "1 | box7", false),
                (
                    "GetBox(7).Map(p => (from char y in Flag switch { true => p.Id.ToString().ToCharArray(), "
                        + "_ => p.Id.ToString().ToLower().ToCharArray() } select y).Count())",
                    "1 | box7",
                    false),
                ($"GetBox(7).Then(p => GetBox(p.Id)).Map(p => {TextQuery})", "1 | box7 box7", false),
                ($"from p in GetBox(7) let n = {TextQuery} select n", "1 | box7", false),
                ($"GetBox(7).Then(p => Start({TextQuery}))", "1 | box7 start1", false),
                (
                    $"GetBox(7).Then(p => ForEach(from char y in {Text} select y, y => Start(y))).Map(x => x[0])",
                    "55 | box7 start55",
                    false),
                ($"GetBox(7).Map(p => (from char y in ({Text}) select y).Count())", "1 | box7", false),
                (
                    $"GetBox(7).Map(p => (from int x in new[] {{ 1, 2 }} from char y in {Text} select y).Count())",
                    "2 | box7",
                    false),
                ($"GetBox(7).Map(p => {LateQuery})", "7 | box7", true),
                (
                    "GetBox(7).Map(p => (from int y in Flag ? LateValues.A(p.Id) : new[] { 3 } select y).Single())",
                    "7 | box7",
                    true),
                ($"from p in GetBox(7) let n = {LateQuery} select n", "7 | box7", true),
                (
                    "GetBox(7).Map(p => (from int y in Flag switch { true => LateValues.A(p.Id), "
                        + "_ => LateValues.B(p.Id) } select y).Single())",
                    "7 | box7",
                    true)
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(TypedFromDataRows))]
    public async Task Run_Should_PreserveTheDataQuery_When_ATypedFromSourceUsesABranch(
        (string Body, string Expected, bool Late) row,
        bool useReference)
    {
        // arrange
        var (body, expected, late) = row;

        // act
        var actual = await ObserveAsync(body, useReference, expected, addLateValues: late, expectNoDiagnostics: true);

        // assert
        Assert.Equal(expected, actual);
    }

    private static async Task<string> ObserveAsync(
        string body,
        bool useReference,
        string expected,
        bool addLateStep = false,
        string? selector = null,
        bool executePlain = true,
        bool addLateValues = false,
        bool expectNoDiagnostics = false)
    {
        const string imports = """
            using System.IO;
            using System.Linq;
            using Foam;
            using Library;
            using static App.SExtensions;
            using static Foam.Flow;
            using static Library.SExtensions;
            namespace App;
            """;
        var test = new CompilationTest(
            imports
                + "\n"
                + $$"""
                public static partial class S
                {
                    [Step] public sealed partial record Begin(int Value)
                    {
                        private int Execute() => Journal.Add("start" + Value, Value);
                    }
                }
                [Step] public sealed partial record Job(bool Flag)
                {
                    private IStep<int> Execute() => {{body}};
                }
                """);
        byte[]? image = null;
        if (useReference)
        {
            image = s_library.Value;
            test.AddReference(MetadataReference.CreateFromImage(image));
        }
        else
        {
            test.Add(Library, "Library.cs");
        }

        if (addLateStep)
        {
            test.Add("namespace App; internal sealed partial record Late(int Value);", "Late.cs");
        }

        var run = test.Run(allowAuthoredErrors: true);
        if (addLateValues)
        {
            var driver = CSharpGeneratorDriver
                .Create(
                    [new LateValuesGenerator().AsSourceGenerator()],
                    parseOptions: (CSharpParseOptions)run.Input.SyntaxTrees.First().Options)
                .RunGeneratorsAndUpdateCompilation(
                    run.Output,
                    out var output,
                    out _,
                    TestContext.Current.CancellationToken);
            Assert.Null(driver.GetRunResult().Results.Single().Exception);
            run = run with { Output = (CSharpCompilation)output };
        }
        if (addLateStep)
        {
            run.AssertValid();
            var generated = CSharpSyntaxTree.ParseText(
                LateStep,
                (CSharpParseOptions)run.Input.SyntaxTrees.First().Options,
                cancellationToken: TestContext.Current.CancellationToken);
            run = run with { Output = run.Output.AddSyntaxTrees(generated) };
            run.AssertValid();
        }

        var authored = CSharpSyntaxTree.ParseText(
            imports + $"\npublic sealed record Plain(bool Flag) {{ public IStep<int> Create() => {body}; }}",
            (CSharpParseOptions)run.Input.SyntaxTrees.First().Options,
            cancellationToken: TestContext.Current.CancellationToken);
        var plain = run.Output.AddSyntaxTrees(authored);
        if (selector is not null)
        {
            var query = authored.GetRoot().DescendantNodes().OfType<QueryExpressionSyntax>().Single();
            var operation =
                Assert.IsType<ITranslatedQueryOperation>(
                    plain.GetSemanticModel(authored).GetOperation(query),
                    exactMatch: false);
            var invocation = Assert.IsType<IInvocationOperation>(operation.Operation, exactMatch: false);
            var method = invocation.TargetMethod;
            Assert.Equal(selector, $"{method.Name}:{method.Parameters[^1].Name}");
        }

        var diagnostics = await run.AnalyzeAsync();
        if (expectNoDiagnostics)
        {
            Assert.DoesNotContain(
                run.GeneratorDiagnostics.Concat(diagnostics),
                issue => issue.Id.StartsWith("FOAM", StringComparison.Ordinal) || issue.Id is "AD0001" or "AD0002");
        }

        var issues = diagnostics
            .Where(static issue => issue.Severity == DiagnosticSeverity.Error)
            .Select(static issue => issue.Id)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (issues.Length > 0 || expected.StartsWith("FOAM", StringComparison.Ordinal))
        {
            return string.Join(", ", addLateStep ? issues : issues.Distinct());
        }

        run.AssertValid();
        run.AssertNoResultUseInPlan();
        return await ExecuteAsync(plain, image, executePlain);
    }

    private sealed class LateValuesGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
            => context.RegisterSourceOutput(
                context.CompilationProvider,
                static (production, _) =>
                    production.AddSource(
                        "LateValues.g.cs",
                        """
                        namespace App;

                        internal static class LateValues
                        {
                            public static int[] A(int value) => [value];
                            public static int[] B(int value) => [value + 10];
                        }
                        """));
    }

    private static async Task<string> ExecuteAsync(Compilation output, byte[]? library, bool executePlain)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var stream = new MemoryStream();
        var emit = output.Emit(stream, cancellationToken: cancellationToken);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        stream.Position = 0;
        var loadContext = new AssemblyLoadContext(nameof(QuerySelectionTests), isCollectible: true);
        try
        {
            var dependency = library is null ? null : loadContext.LoadFromStream(new MemoryStream(library));
            var assembly = loadContext.LoadFromStream(stream);
            var type = assembly.GetType("App.Job", throwOnError: true)!;
            var journal = (dependency ?? assembly).GetType("Library.Journal", throwOnError: true)!;
            var method = typeof(QuerySelectionTests)
                .GetMethod(nameof(CompareAsync), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(type);
            Func<IStep<int>>? authored = null;
            // A result conversion or Ok(step) requires a plan; only the C# binding can be compared in those cases.
            if (executePlain)
            {
                var plain = assembly.GetType("App.Plain", throwOnError: true)!;
                authored =
                    plain
                        .GetMethod("Create")!
                        .CreateDelegate<Func<IStep<int>>>(Activator.CreateInstance(plain, [true]));
            }
            return await (Task<string>)
                method.Invoke(null, [Activator.CreateInstance(type, [true]), authored, journal.GetProperty("Trace")!])!;
        }
        finally
        {
            loadContext.Unload();
        }
    }

    private static async Task<string> CompareAsync<T>(T step, Func<IStep<int>>? create, PropertyInfo trace)
        where T : IStep<int>
    {
        var context = StepRuntime.Default.CreateContext(cancellationToken: TestContext.Current.CancellationToken);
        var plan = (Plan<T, int>)typeof(T).GetProperty("Plan")!.GetValue(null)!;
        Assert.True(plan.Root.HasCompiledMethod);

        var compiled = await RecordAsync(() => context.Runtime.RunAsync(plan, step, context));
        var walked = await RecordAsync(() =>
            context.Runtime.RunAsync(plan.RewriteWithoutCompiledMethods(), step, context)
        );
        Assert.Equal(compiled, walked);
        if (create is not null)
        {
            var authored = await RecordAsync(() =>
                TestExecutor.ExecuteAsync(create(), cancellationToken: context.CancellationToken)
            );
            Assert.Equal(authored, compiled);
        }
        return compiled;

        async Task<string> RecordAsync(Func<ValueTask<Result<int>>> run)
        {
            trace.SetValue(null, "");
            var result = await run();
            var value = result.IsOk ? result.Value.ToString() : result.Error.Value.ToString();
            return $"{value} | {((string)trace.GetValue(null)!).Trim()}";
        }
    }
}
