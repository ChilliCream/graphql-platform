using System.Runtime.Loader;

namespace Foam.Analyzers.Tests;

public sealed class PrivateResultTests
{
    private const string Inline = "(Read({0}) ? Ok(7) : Error(new Missing()))";
    private const string InlineCheck = "(Read({0}) ? Ok() : Error(new Missing()))";

    [Theory]
    [InlineData("from x in {0} from y in new Load(x) select y", "Id", Inline)]
    [InlineData("from x in new Load(Id) from y in {0} select y", "x", Inline)]
    [InlineData("from x in new Load(Id) where {0} select x", "x", InlineCheck)]
    [InlineData("from x in new Load(Id) select {0}", "x", Inline)]
    [InlineData("new Load(Id).Then(x => {0})", "x", Inline)]
    [InlineData("new Load(Id).Do(x => {0})", "x", InlineCheck)]
    [InlineData("Id != 0 ? {0} : new Load(6)", "Id", Inline)]
    [InlineData("Id == 0 ? new Load(6) : {0}", "Id", Inline)]
    [InlineData("Id switch {{ 0 => new Load(6), _ => {0} }}", "Id", Inline)]
    [InlineData("Id switch {{ not 0 => {0}, _ => new Load(6) }}", "Id", Inline)]
    [InlineData("ForEach(new[] {{ 1, Id, 2 }}, x => {0}).Map(xs => xs.Length)", "x", Inline)]
    [InlineData("WhenAll({0}, new Load(6)).Map((x, y) => x + y)", "Id", Inline)]
    [InlineData("{0}", "Id", Inline)]
    [InlineData("new Around<int>({0})", "Id", Inline)]
    [InlineData("{0}.MapError(_ => new Renamed())", "Id", Inline)]
    [InlineData("{0}.OrElse(_ => new Load(8))", "Id", Inline)]
    [InlineData("new Reject().OrElse(_ => {0})", "Id", Inline)]
    [InlineData(
        "{0}",
        "Id",
        "(Read(Argument(\"second\", {0}) + Argument(\"first\", 0)) ? Ok(7) : Error(new Missing()))")]
    public async Task Execute_Should_MatchTheInlineOutcomeAndCalls_When_AResultMethodRuns(
        string template,
        string input,
        string inlineOutcome)
    {
        // arrange
        var inline = string.Format(template, string.Format(inlineOutcome, input));
        var call = string.Format(
            template,
            inlineOutcome switch
            {
                InlineCheck => $"Check({input})",
                Inline => $"this.Parse({input})",
                _ => "Parse(second: Argument(\"second\", Id), first: Argument(\"first\", 0))"
            });
        var test = new CompilationTest(
            $$"""
            using System;
            using System.Collections.Concurrent;
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            using static Trace;

            public sealed record Missing;
            public sealed record Renamed;
            public static class Trace
            {
                private static readonly ConcurrentQueue<string> s_entries = new();
                public static void Add(string entry) => s_entries.Enqueue(entry);
                public static bool Read(int value)
                {
                    Add($"read {value}");
                    return value switch
                    {
                        -2 => throw new InvalidOperationException("parse fault"),
                        _ => value > 0
                    };
                }
                public static int Argument(string name, int value) { Add(name); return value; }
                public static string Take()
                {
                    var text = string.Join(",", s_entries);
                    s_entries.Clear();
                    return text;
                }
            }
            [Step] public sealed partial record Load(int Id)
            {
                private int Execute() { Trace.Add($"load {Id}"); return Id; }
            }
            [Step] public sealed partial record Reject
            {
                private Result<int> Execute() => Error(new Missing());
            }
            [Step] public sealed partial record Around<T>(IStep<T> Next)
            {
                private IStep<T> Execute() => Ok(Start()).Then(Next);
                private static Unit Start() { Trace.Add("around"); return default; }
            }
            [Step] public sealed partial record Inlined(int Id)
            {
                private IStep<int> Execute() => {{inline}};
            }
            [Step] public sealed partial record Called(int Id)
            {
                private IStep<int> Execute() => {{call}};
                private Result<int> Parse(int value) => Read(value) ? Ok(7) : Error(new Missing());
                private static Result<int> Parse(int first, int second) => Read(first + second) ? Ok(7) : Error(new Missing());
                private static Result<Unit> Check(int value) => Read(value) ? Ok() : Error(new Missing());
            }
            public static class Host
            {
                public static async Task<string[]> RunAsync()
                {
                    string[] results = new string[16];
                    var i = 0;
                    foreach (var id in new[] { 1, -1, 0, -2 })
                    {
                        var inline = new Inlined(id);
                        var called = new Called(id);
                        results[i++] = await Show(Inlined.Plan, inline);
                        results[i++] = await Show(Called.Plan, called);
                        results[i++] = await Show(Inlined.Plan.RewriteWithoutCompiledMethods(), inline);
                        results[i++] = await Show(Called.Plan.RewriteWithoutCompiledMethods(), called);
                    }
                    return results;
                }
                private static async Task<string> Show<T>(Plan<T, int> plan, T step) where T : IStep<int>
                {
                    try
                    {
                        var result = await StepRuntime.Default.RunAsync(plan, step, default);
                        return (result.IsOk ? $"ok {result.Value}" : $"error {result.Error}") + ": " + Trace.Take();
                    }
                    catch (InvalidOperationException exception) when (exception.Message == "parse fault")
                    {
                        return "threw: " + Trace.Take();
                    }
                }
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(diagnostics);
        run.AssertValid();
        Assert.Equal(ReadErrors(run, "Inlined"), ReadErrors(run, "Called"));
        var results = await ExecuteAsync(run);
        Assert.All(results.Chunk(4), row => Assert.Equal(Enumerable.Repeat(row[0], 4), row));
    }

    [Theory]
    [InlineData("from x in Parse(Input) from y in new Write(x) select y", "FOAM401")]
    [InlineData("Parse(Input).Then(x => new Read(x))", "FOAM501")]
    [InlineData("from x in Ok(Input) let y = Parse(x) select 1", "FOAM214")]
    [InlineData("Ok(Input).Map(x => Parse(x)).Map(_ => 1)", "FOAM205")]
    [InlineData("Ok(Input).Do(x => Validate(x)).Then(x => new Write(x))", null)]
    public async Task Analyze_Should_PreserveExistingRules_When_ACompositionCallsAResultMethod(
        string body,
        string? expected)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;

            public sealed record Item;
            public sealed class Checked;
            public sealed class Session;
            [Step] public sealed partial record Write([Requires<Checked>] Item Item)
            {
                private int Execute() => 1;
            }
            [Step] public sealed partial record Verify([Ensures<Checked>] Item Item)
            {
                private IStep<Unit> Execute() => Check(Item) ? Ok() : Error(new Denied());
                private static bool Check([Proves<Checked>] Item item) => item is not null;
            }
            public sealed record Denied;
            [Step, Requires<Session>] public sealed partial record Read(Item Item)
            {
                private int Execute() => 1;
            }
            [Step] public sealed partial record Operation([Requires<Checked>] Item Input)
            {
                private IStep<int> Execute() => {{body}};
                private static Result<Item> Parse(Item item) => Ok(item);
                private static Result<Unit> Validate(Item item) => Ok();
            }
            """);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal(expected is null ? [] : [expected], diagnostics.Select(static d => d.Id));
    }

    [Theory]
    [InlineData("private static Result<int> Parse(int id) => default;", "FOAM206")]
    [InlineData("private static Result<int> Parse([Proves<Checked>] int id) => Ok(id);", "FOAM405")]
    public async Task Analyze_Should_RejectTheMethod_When_ItCannotSupplyAResultContract(string method, string expected)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;

            public sealed class Checked;
            [Step] public sealed partial record Operation(int Id)
            {
                private IStep<int> Execute() => Parse(Id);
                {{method}}
            }
            """);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal([expected], diagnostics.Select(static d => d.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_RejectAnUnverifiedError_When_GenerationChangesTheSelectedOverload(bool nested)
    {
        // arrange
        const string plan = "Find(new Seed()).MapError(_ => new Translated())";
        var body = nested ? "Load()" : plan;
        var helper = nested ? $"private IStep<int> Load() => {plan};" : "";
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;

            public sealed record Original;
            public sealed record Missing;
            public sealed record Translated;
            [Step] public sealed partial record Seed { private int Execute() => 1; }
            [Step] public sealed partial record Read
            {
                private IStep<int> Execute() => {{body}};
                {{helper}}
                private static Result<int> Find(object value) => Error(new Original());
                private static Result<int> Find(IStep<int, Never> value) => Error(new Missing());
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal(["Translated"], ReadErrors(run, "Read"));
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM206", diagnostic.Id);
        Assert.Equal(
            "The call 'Find(new Seed())' in 'global::Read' can return an error not in the generated contract. "
                + "Give the argument an explicit type or give the intended method its own name. "
                + "See https://chillicream.com/docs/foam/diagnostics/foam206 or "
                + "docs/diagnostics/foam206.md in the Foam package.",
            diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("object", "Ok<object>(new Load(id))", "new Load(id)")]
    [InlineData("Write", "Ok(value: new Write(new Item(id)))", "new Write(new Item(id))")]
    [InlineData("object", "Error(new Load(id))", "new Load(id)")]
    [InlineData("object", "Ok((object)new Load(id))", "new Load(id)")]
    [InlineData("object", "Ok(id == 0 ? (object)new Load(id) : id)", "new Load(id)")]
    [InlineData("object", "Forward(id)", "new Load(id)")]
    [InlineData("int", "Ok(new Load(id))", "new Load(id)")]
    [InlineData("object", "Ok<object>(Ok(id))", "Ok(id)")]
    [InlineData("object", "Ok<object>((Result<int>)new Load(id))", "(Result<int>)new Load(id)")]
    public async Task Analyze_Should_ReportOnlyThePayload_When_AnOutcomeHidesAComputation(
        string valueType,
        string outcome,
        string site)
    {
        // arrange
        var test = CreateResultTest(
            "from x in Find(Id) from y in Find(Id) select 1",
            $"private static Result<{valueType}> Find(int id) => {outcome}; "
                + "private static Result<object> Forward(int id) => Ok<object>(new Load(id));");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(("FOAM205", site), ReadDiagnostic(diagnostic));
        if (valueType == "Write")
        {
            Assert.Equal(
                "'new Write(new Item(id))' creates an unexecuted step in 'Operation'. The step requires 'Checked'. "
                    + "Foam cannot check a step's conditions inside a value. "
                    + "Run the step with 'from' or 'Then' and pass on its returned value instead. "
                    + "See https://chillicream.com/docs/foam/diagnostics/foam205 or "
                    + "docs/diagnostics/foam205.md in the Foam package.",
                diagnostic.GetMessage());
        }
        else
        {
            Assert.Contains(" as data.", diagnostic.GetMessage(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Analyze_Should_ReportTheHiddenStep_When_AnErrorWidensItsType()
    {
        // arrange
        var test = CreateResultTest(
            "Find(Id)",
            "private static Result<int> Find(int id) => Error((object)new Load(id));");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal(
            [("FOAM302", "Error((object)new Load(id))"), ("FOAM205", "new Load(id)")],
            diagnostics.Select(ReadDiagnostic));
    }

    [Fact]
    public async Task Analyze_Should_ReportOnlyTheUnsupportedExpression_When_NoPlanCanBeEmitted()
    {
        // arrange
        var test = CreateResultTest(
            "from x in Find(Id) from y in Find(x) from z in checked(new Load(y)) select z",
            "private static Result<int> Find(int id) => Ok(id);");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(run.Output.GetTypeByMetadataName("Operation")!.GetMembers("__FoamSharedPlan"));
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM201", diagnostic.Id);
        Assert.Contains("checked(new Load(y))", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Analyze_Should_ReportAResultUsedAsData_When_ItIsNotAPlanCall()
    {
        // arrange
        var test = CreateResultTest(
            "from x in Find(Id) select Find(x).IsOk ? x : 0",
            "private static Result<int> Find(int id) => Ok(id);");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Single(run.Output.GetTypeByMetadataName("Operation")!.GetMembers("__FoamSharedPlan"));
        Assert.Equal(("FOAM205", "Find(x)"), ReadDiagnostic(Assert.Single(diagnostics)));
    }

    [Theory]
    [InlineData("OrElse(_ => new Load(5))")]
    [InlineData("MapError(_ => new Missing())")]
    [InlineData("OrElse(_ => Ok(5)).MapError(_ => new Missing())")]
    public async Task Analyze_Should_NotSuggestRemovingRecovery_When_TheOutcomeIsUnreadable(string recovery)
    {
        // arrange
        var test = CreateResultTest(
            $"Find(Id).{recovery}",
            """
            private static Result<int> Find(int id)
            {
                var result = id == 0 ? Error(new Missing()) : Ok(id);
                return result;
            }
            """);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal(("FOAM206", "result"), ReadDiagnostic(Assert.Single(diagnostics)));
    }

    [Fact]
    public async Task Analyze_Should_ReportEachUnclearReturnOnce_When_SeveralCallsReachTheMethod()
    {
        // arrange
        var test = CreateResultTest(
            "from x in Find(Id) from y in Find(x) from z in Forward(y) select z",
            """
            private static Result<int> Forward(int id) => Find(id);

            private static Result<int> Find(int id)
            {
                if (id == 0)
                {
                    return default;
                }
                var other = Ok(id);
                return other;
            }
            """);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal([("FOAM206", "default"), ("FOAM206", "other")], diagnostics.Select(ReadDiagnostic));
    }

    [Theory]
    [InlineData("new Load(id)", "FOAM206", "new Load(id)")]
    [InlineData("id == 0 ? new Load(id) : Ok(id)", "FOAM206", "new Load(id)")]
    [InlineData("Error((object)new Missing())", "FOAM302", "Error((object)new Missing())")]
    public async Task Analyze_Should_ReportOneErrorAtTheReturn_When_TheOutcomeIsNotSupported(
        string outcome,
        string id,
        string site)
    {
        // arrange
        var test = CreateResultTest("Find(Id)", $"private static Result<int> Find(int id) => {outcome};");

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal((id, site), ReadDiagnostic(Assert.Single(diagnostics)));
    }

    [Theory]
    [InlineData(
        "from x in Ok(Id) let y = Find(x) select 1",
        "Ok(id)",
        "'let' treats the result of 'Find(x)' as data in 'Operation'. "
            + "Use 'from' or 'Then' to continue with the value or propagate the error.",
        "foam214")]
    [InlineData(
        "Find(Id)",
        "default",
        "The private result method 'Find' returns an unclear outcome: 'default'. "
            + "Return 'Ok(value)' for success or 'Error(error)' with the concrete error for failure.",
        "foam206")]
    public async Task Analyze_Should_NameTheRealProblem_When_AResultMethodIsUsedIncorrectly(
        string plan,
        string outcome,
        string message,
        string page)
    {
        // arrange
        var test = CreateResultTest(plan, $"private static Result<int> Find(int id) => {outcome};");

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal(
            $"{message} See https://chillicream.com/docs/foam/diagnostics/{page} "
                + $"or docs/diagnostics/{page}.md in the Foam package.",
            Assert.Single(diagnostics).GetMessage());
    }

    [Theory]
    [InlineData("FindInPlan(Id)", "Ok(new Load(id))", "FOAM205", "new Load(id)")]
    [InlineData("FindInPlan(Id)", "new Load(id)", "FOAM206", "new Load(id)")]
    [InlineData("Find(Id).Then(FindInPlan)", "Ok(new Load(id))", "FOAM205", "new Load(id)")]
    [InlineData("Find(Id).Then(FindInPlan)", "new Load(id)", "FOAM206", "new Load(id)")]
    [InlineData(
        "FindInPlan(Id)",
        "Ok((new Write(new Item(id)), 1))",
        "FOAM205",
        "new Write(new Item(id))",
        "(Write, int)")]
    public async Task Analyze_Should_ReportTheOutcomeOnce_When_AResultMethodRunsInsideAPrivatePlan(
        string plan,
        string outcome,
        string id,
        string site,
        string value = "int")
    {
        // arrange
        var test = CreateResultTest(
            plan,
            $"private static Result<{value}> Find(int id) => {outcome}; "
                + (
                    value == "int"
                        ? "private static IStep<int> FindInPlan(int id) => Find(id);"
                        : "private static IStep<int> FindInPlan(int id) => from saved in Find(id) select saved.Item2;"));

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal((id, site), ReadDiagnostic(Assert.Single(diagnostics)));
    }

    [Theory]
    [InlineData("private static Result<int> Save(IStep<int> step) => Ok(step);", "Save(new Load(Id))")]
    [InlineData("private static Result<T> Save<T, TKind>(IRunnable<T, TKind> step) => Ok(step);", "Save(new Load(Id))")]
    [InlineData(
        "private static Result<T> Save<T, TStep, TKind>(TStep step) "
            + "where TStep : IRunnable<T, TKind> => Ok<T, TKind>(step);",
        "Save<int, Load, Never>(new Load(Id))")]
    public async Task Analyze_Should_ReportTheArgument_When_OkWouldRunAStepInAResultMethod(string method, string call)
    {
        // arrange
        var test = CreateResultTest(call, method);
        var twin = CreateResultTest("Ok(new Load(Id))", "");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        var inlineDiagnostics = await twin.Run().AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal(("FOAM205", "step"), ReadDiagnostic(Assert.Single(diagnostics)));
        Assert.Empty(inlineDiagnostics);
    }

    [Theory]
    [InlineData("(Write, int)", "Ok((new Write(new Item({0})), 1))")]
    [InlineData("Write[]", "Ok<Write[]>([new Write(new Item({0}))])")]
    [InlineData("object", "Ok<object>(new {{ Value = new Write(new Item({0})) }})")]
    [InlineData("Box", "Ok(new Box(new Write(new Item({0}))))")]
    public async Task Analyze_Should_RejectTheGuardedStepAsData_When_AnOutcomeStoresItInAValue(
        string type,
        string outcome)
    {
        // arrange
        var authored = string.Format(outcome, "id");
        var inline = string.Format(outcome, "Id");
        var test = CreateResultTest(
            "from saved in Save(Id) select 1",
            $"private static Result<{type}> Save(int id) => {authored};");
        var twin = CreateResultTest($"from saved in {inline} select 1", "");

        // act
        var diagnostics = await test.Run().AnalyzeAsync();
        var inlineDiagnostics = await twin.Run().AnalyzeAsync();

        // assert
        Assert.Equal(("FOAM205", "new Write(new Item(id))"), ReadDiagnostic(Assert.Single(diagnostics)));
        Assert.Equal("FOAM205", Assert.Single(inlineDiagnostics).Id);
    }

    [Fact]
    public async Task Analyze_Should_RejectExecution_When_AResultStoresAGuardedStep()
    {
        // arrange
        var test = CreateResultTest(
            "from saved in Save(Id) from x in saved.Item1 select x",
            "private static Result<(Write, int)> Save(int id) => Ok((new Write(new Item(id)), 1));");
        var twin = CreateResultTest(
            "from saved in Ok((new Write(new Item(Id)), 1)) from x in saved.Item1 select x",
            "");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        var inlineDiagnostics = await twin.Run().AnalyzeAsync();

        // assert
        Assert.Empty(run.Output.GetTypeByMetadataName("Operation")!.GetMembers("__FoamSharedPlan"));
        Assert.Equal("FOAM214", Assert.Single(diagnostics).Id);
        Assert.Contains(inlineDiagnostics, static diagnostic => diagnostic.Id == "FOAM214");
    }

    [Fact]
    public async Task Analyze_Should_AllowTheStepAsData_When_AnOutcomeStoresAnUnguardedStep()
    {
        // arrange
        var test = CreateResultTest(
            "from saved in Save(Id) select saved.Item2",
            "private static Result<(Load, int)> Save(int id) => Ok((new Load(id), 1));");
        var twin = CreateResultTest("from saved in Ok((new Load(Id), 1)) select saved.Item2", "");

        // act
        var diagnostics = await test.Run().AnalyzeAsync();
        var inlineDiagnostics = await twin.Run().AnalyzeAsync();

        // assert
        Assert.Empty(diagnostics);
        Assert.Empty(inlineDiagnostics);
    }

    [Theory]
    [InlineData("Ok(Seeds.Plant(id).Id)", "FOAM309")]
    [InlineData("id == 1 ? Error(new Missing()) : id == 2 ? Error(new Other()) : Ok(Seeds.Plant(id).Id)", "FOAM310")]
    public async Task Analyze_Should_CheckRecovery_When_AnOutcomeUsesAGeneratedFactory(string outcome, string expected)
    {
        // arrange
        const string next = "OrElse(e => e switch { Missing => new Load(8) })";
        var plan = expected == "FOAM309" ? "Find(Id).OrElse(e => new Load(8))" : "Find(Id)";
        var inline = outcome.Replace("id", "Id", StringComparison.Ordinal);
        var test = CreateResultTest(plan, $"private static Result<int> Find(int id) => {outcome};");
        var twin = CreateResultTest(expected == "FOAM309" ? $"({inline}).OrElse(e => new Load(8))" : inline, "");
        foreach (var candidate in new[] { test, twin })
        {
            AddSeedFactory(candidate);
            if (expected == "FOAM310")
            {
                candidate.Add(
                    $$"""
                    using Foam;
                    [Step] public sealed partial record Use(int Id)
                    {
                        private IStep<int> Execute() => new Operation(Id).{{next}};
                    }
                    """,
                    "Use.cs");
            }
        }

        // act
        var diagnostics = await test.Run().AnalyzeAsync();
        var inlineDiagnostics = await twin.Run().AnalyzeAsync();

        // assert
        Assert.Equal(expected, Assert.Single(diagnostics).Id);
        Assert.Equal(expected, Assert.Single(inlineDiagnostics).Id);
    }

    [Fact]
    public async Task Generate_Should_KeepTheContractOpen_When_TheErrorTypeIsUnknownBeforeGeneration()
    {
        // arrange
        var test = CreateResultTest(
            "Find(Id)",
            "private static Result<int> Find(int id) => Error(Seeds.Plant(id).Id);");
        AddSeedFactory(test);

        // act
        var run = test.Run();

        // assert
        var contract = Assert.Single(
            run.Output.GetTypeByMetadataName("Operation")!.GetAttributes(),
            attribute => attribute.AttributeClass?.Name == "StepContractAttribute");
        Assert.Contains(contract.NamedArguments, static arg => arg.Key == "HasOpenErrors" && arg.Value.Value is true);
    }

    private static void AddSeedFactory(CompilationTest test)
        => test.Add(
            """
            using Foam;
            public static partial class Seeds
            {
                [Step] public sealed partial record Plant(int Id) { private int Execute() => Id; }
            }
            """,
            "Seeds.cs");

    private static (string Id, string Site) ReadDiagnostic(Microsoft.CodeAnalysis.Diagnostic diagnostic)
        => (diagnostic.Id, diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));

    private static CompilationTest CreateResultTest(string plan, string helpers)
        => new(
            $$"""
            using Foam;
            using static Foam.Flow;

            public sealed record Missing;
            public sealed record Other;
            public sealed record Item(int Id);
            public sealed record Box(Write Value);
            public sealed class Checked;
            [Step] public sealed partial record Load(int Id) { private int Execute() => Id; }
            [Step] public sealed partial record Write([Requires<Checked>] Item Item)
            {
                private int Execute() => Item.Id;
            }
            [Step] public sealed partial record Operation(int Id)
            {
                private IStep<int> Execute() => {{plan}};
                {{helpers}}
            }
            """);

    private static string[] ReadErrors(RunResult run, string name)
        => run.Output.GetTypeByMetadataName(name + "+Error")
            ?.GetUnionCaseFactories()
            .SelectMany(static factory => factory.Parameters)
            .Select(static parameter => parameter.Type.ToDisplayString())
            .ToArray()
        ?? [];

    private static async Task<string[]> ExecuteAsync(RunResult run)
    {
        using var image = new MemoryStream();
        var emission = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emission.Success, string.Join(Environment.NewLine, emission.Diagnostics));
        image.Position = 0;
        var context = new AssemblyLoadContext(nameof(PrivateResultTests), isCollectible: true);
        try
        {
            var host = context.LoadFromStream(image).GetType("Host", throwOnError: true)!;
            return await (Task<string[]>)host.GetMethod("RunAsync")!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }
    }
}
