using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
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
            public Free Free => new(Id);
            public Work Work => new(Id);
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

    private static async Task<string> ObserveAsync(
        string body,
        bool useReference,
        string expected,
        bool addLateStep = false,
        string? selector = null,
        bool executePlain = true)
    {
        const string imports = """
            using System.IO;
            using Foam;
            using Library;
            using static App.Steps;
            using static Foam.Flow;
            using static Library.Steps;
            namespace App;
            """;
        var test = new CompilationTest(
            imports
                + "\n"
                + $$"""
                [Step] public sealed partial record Begin(int Value)
                {
                    private int Execute() => Journal.Add("start" + Value, Value);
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

        var issues = (await run.AnalyzeAsync())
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
