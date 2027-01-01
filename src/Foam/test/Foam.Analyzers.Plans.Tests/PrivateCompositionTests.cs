using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.Loader;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.Analyzers.Tests;

public sealed class PrivateCompositionTests
{
    [Theory]
    [InlineData("Load(Id)", 3, "7")]
    [InlineData("from id in Reads.Read(Id) from value in Load(id) select value", 3, "7")]
    [InlineData("Reads.Read(Id).Then(Load)", 3, "7")]
    [InlineData("Reads.Read(Id).Do(id => Pass(id))", 3, "3")]
    [InlineData("from id in Reads.Read(Id) where Pass(id) select id", 3, "3")]
    [InlineData("from id in Reads.Read(Id) select Ok(Load(id))", 3, "7")]
    [InlineData("Id > 0 ? Ok(Load(Id)) : Ok(0)", 3, "7")]
    [InlineData("Id switch { > 0 => Ok(Load(Id)), _ => Ok(0) }", 3, "7")]
    [InlineData("ForEach(new[] { Id }, id => Load(id)).Map(items => items[0])", 3, "7")]
    [InlineData("WhenAll(Load(Id), Load(2)).Map((left, right) => left + right)", 3, "12")]
    [InlineData("Operators.Wrap(Load(Id))", 3, "7")]
    [InlineData("Load(Id).Retry(Schedule.On<Missing>(Schedule.Recurs(1)))", 3, "7")]
    [InlineData("Bridge(Id)", 3, "7")]
    [InlineData("Load(Id)", -1, "Missing { Id = -1 }")]
    [InlineData("Load(Id).MapError(_ => new Denied(-1))", -1, "Denied { Id = -1 }")]
    [InlineData("Load(Id).OrElse(_ => Ok(2))", -1, "2")]
    public async Task Run_Should_ReturnThePlanOutcome_When_ThePlanCallsAPrivateMethod(
        string body,
        int id,
        string expected)
    {
        // arrange
        var test = Create(
            body,
            """
            private static IStep<int> Load(int id) { return Reads.Read(id).Map(value => value * 2 + 1); }
            private IStep<Unit> Pass(int id) => Reads.Read(id).Map(_ => default(Unit));
            """
                + (
                    body == "Bridge(Id)"
                        ? "\nprivate IStep<int> Bridge(int id) => Operators.Wrap(Reads.Read(id)).Then(Load);"
                        : ""),
            id);

        // act
        var values = await Invoke(test.Run());

        // assert
        Assert.Equal([expected, expected], values);
    }

    [Theory]
    [InlineData("Ok(Id).Map(Project)", "private static int Project(int n) => n + 1;", "4")]
    [InlineData("Reads.Read(Id).Map(this.Project)", "private int Project(int n) => n + Id;", "6")]
    [InlineData(
        "Load(Id)",
        "private IStep<int> Load(int n) => Reads.Read(n).Map(Project); private int Project(int n) => n + Id;",
        "6")]
    [InlineData(
        "Ok(\"blue\").Map<string, object>(Project).Map(x => x.ToString()!.Length)",
        "private static string Project(object x) => x.ToString()!;",
        "4")]
    [InlineData(
        "Reads.Read(Id).Map(Project).Map(x => x * 2)",
        "private static int Project(string n) => n.Length; private static int Project(int n) => n + 2;",
        "10")]
    [InlineData(
        "WhenAll(Reads.Read(Id), Ok(4)).Map(Project)",
        "private static int Project(int left, int right) => left * right;",
        "12")]
    public async Task Run_Should_ProjectTheValue_When_MapTakesAMethodGroup(string body, string method, string expected)
    {
        // arrange
        var test = Create(body, method);

        // act
        var values = await Invoke(test.Run());

        // assert
        Assert.Equal([expected, expected], values);
    }

    [Theory]
    [InlineData("Result<int>", "FOAM201")]
    [InlineData("IStep<int>", "FOAM231")]
    public async Task Analyze_Should_ReportOneIssue_When_MapTakesAPrivateComputation(string type, string expected)
    {
        // arrange
        var test = Create("Reads.Read(Id).Map(Project).Map(_ => 1)", $"private {type} Project(int n) => Ok(n);");

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal(expected, issue.Id);
        var text = run.Input.SyntaxTrees.Single().GetText(TestContext.Current.CancellationToken);
        Assert.Equal("Project", text.ToString(issue.Location.SourceSpan));
    }

    [Theory]
    [InlineData(3, "4")]
    [InlineData(-1, "Missing { Id = -1 }")]
    public async Task Run_Should_MatchTheInlineResult_When_APrivatePlanCallsAPrivateResultMethod(
        int id,
        string expected)
    {
        // arrange
        var called = Create(
            "Load(Id)",
            """
            private IStep<int> Load(int id) => Parse(id);
            private static Result<int> Parse(int id) => id > 0 ? Ok(id + 1) : Error(new Missing(id));
            """,
            id);
        var inline = Create("Id > 0 ? Ok(Id + 1) : Error(new Missing(Id))", "", id);

        // act
        var run = called.Run();
        var diagnostics = await run.AnalyzeAsync();
        var expectedValues = await Invoke(inline.Run());

        // assert
        Assert.Empty(diagnostics);
        Assert.Equal([expected, expected], expectedValues);
        Assert.Equal(expectedValues, await Invoke(run));
        var error = Assert.Single(run.Output.GetTypeByMetadataName("Shop.AddKey")!.GetTypeMembers("Error"));
        Assert.Equal("Missing", Assert.Single(error.GetUnionCaseFactories()).Parameters[0].Type.Name);
    }

    [Fact]
    public void Generate_Should_DeclareTheChildError_When_APlanCallsAPrivateMethod()
    {
        // arrange
        var test = Create("Load()", "private IStep<int> Load() => Reads.Read(Id);");

        // act
        var run = test.Run();
        var owner = run.Output.GetTypeByMetadataName("Shop.AddKey")!;

        // assert
        run.AssertValid();
        var error = Assert.Single(owner.GetTypeMembers("Error"));
        Assert.Equal("Missing", Assert.Single(error.GetUnionCaseFactories()).Parameters[0].Type.Name);
    }

    [Fact]
    public async Task Run_Should_PreserveArgumentOrder_When_ThePrivateMethodIsInAnotherPartialFile()
    {
        // arrange
        var test = Create(
            "from first in Reads.Read(3) from value in this.Load(second: Next(), first: Next()) select value",
            """
            private int _order;
            private int Next() => ++_order;
            """);
        test.Add(
            """
            using Foam;
            using Number = System.Int32;
            namespace Shop;
            public sealed partial record AddKey
            {
                private IStep<Number> Load(Number first, Number second, Number scale = 10)
                    => Reads.Read((Number)(first * scale + second + Id));
            }
            """,
            "Part.cs");

        // act
        var values = await Invoke(test.Run());

        // assert
        Assert.Equal(["24", "24"], values);
    }

    [Fact]
    public async Task Run_Should_UseTheAuthoredDefaults_When_ArgumentsAreOmitted()
    {
        // arrange
        var test = Create(
            "Load()",
            """
            private enum Mode { Active = 6 }
            private IStep<int> Load(Mode mode = Mode.Active, string text = "Hi", int offset = default)
                => Reads.Read((int)mode + text.Length + offset);
            """);

        // act
        var values = await Invoke(test.Run());

        // assert
        Assert.Equal(["8", "8"], values);
    }

    [Fact]
    public async Task Run_Should_PreserveTheParameter_When_AQueryVariableHasTheSameName()
    {
        // arrange
        var test = Create(
            "Load(Id)",
            """
            private IStep<int> Load(int n) => Reads.Read(4)
                .Then(value => from n in Reads.Read(value) select n + 1)
                .Map(value => value + n);
            """);

        // act
        var values = await Invoke(test.Run());

        // assert
        Assert.Equal(["8", "8"], values);
    }

    [Fact]
    public async Task Run_Should_CaptureTheOwner_When_TheOperationIsARecordStruct()
    {
        // arrange
        var test = Create(
            "Load(Id)",
            "private IStep<int> Load(int id) => Reads.Read(Id + id);",
            owner: "public readonly partial record struct AddKey");

        // act
        var values = await Invoke(test.Run());

        // assert
        Assert.Equal(["6", "6"], values);
    }

    [Theory]
    [InlineData("[Requires<WriteScope>]", "", "FOAM501")]
    [InlineData("", "[Requires<WriteScope>]", "FOAM403")]
    public async Task Generate_Should_RejectAnUncheckedCall_When_ItIsInsideAPrivateMethod(
        string attribute,
        string input,
        string expected)
    {
        // arrange
        var test = Create(
            "Load(Id)",
            "private IStep<int> Load(int id) => new Guarded(id);",
            declarations: $$"""
            public sealed class WriteScope;
            [Step] {{attribute}} public sealed partial record Guarded({{input}} int Id)
            {
                private int Execute() => Id;
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Contains(diagnostics, issue => issue.Id == expected);
    }

    [Theory]
    [InlineData("private IStep<int> Load(int id) => id == 0 ? Ok(id) : Ok(Load(id - 1));")]
    [InlineData("private IStep<int> Load(int id) => Next(id);\nprivate IStep<int> Next(int id) => Load(id);")]
    public async Task Generate_Should_RejectTheCycle_When_PrivateMethodsCallEachOther(string members)
    {
        // arrange
        var test = Create("Load(Id)", members);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM231", Assert.Single(diagnostics).Id);
    }

    [Fact]
    public async Task Run_Should_PreserveTheProof_When_ItIsEstablishedAndUsedInTheSameMethod()
    {
        // arrange
        var test = Create(
            "Load(Id)",
            """
            private IStep<int> Load(int id) =>
                from allowed in new Check(id)
                select allowed ? Ok(new Write(id)) : Ok(id);
            """,
            declarations: """
            public sealed class Writable;
            [Step] public sealed partial record Check([Proves<Writable>(When = true)] int Id)
            {
                private bool Execute() => Id > 0;
            }
            [Step] public sealed partial record Write([Requires<Writable>] int Id)
            {
                private int Execute() => Id + 1;
            }
            """);

        // act
        var values = await Invoke(test.Run());

        // assert
        Assert.Equal(["4", "4"], values);
    }

    [Fact]
    public async Task Run_Should_PreserveTheScope_When_ItIsProvidedAndUsedInTheSameMethod()
    {
        // arrange
        var test = Create(
            "Load(Id)",
            "private IStep<int> Load(int id) => Provide(new Guarded(id), new WriteScope(5));",
            declarations: """
            public sealed record WriteScope(int Offset);
            [Step, Requires<WriteScope>] public sealed partial record Guarded(int Id)
            {
                private int Execute([Scoped] WriteScope scope) => Id + scope.Offset;
            }
            """);

        // act
        var values = await Invoke(test.Run());

        // assert
        Assert.Equal(["8", "8"], values);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Run_Should_ObserveTheSameSteps_When_ACompositionUsesAPrivateMethod(bool walked, bool compiledRoot)
    {
        // arrange
        var seen = new ConcurrentQueue<(string Name, string? Path)>();
        using var parent = new Activity("parent").Start();
        var spans = new ConcurrentQueue<Activity>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = static source => source.Name == "ChilliCream.Foam",
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (activity.TraceId == parent.TraceId)
                {
                    spans.Enqueue(activity);
                }
            }
        };
        ActivitySource.AddActivityListener(activityListener);
        var inline = Trace(compiledRoot ? "Reads.Read(4)" : "Provide(Reads.Read(4), (int?)1)", "");
        var local = Trace(
            compiledRoot ? "First()" : "Provide(First(), (int?)1)",
            "private IStep<int> First() => Second();");
        local.Add(
            """
            using Foam;
            namespace Shop;
            public partial record TraceOwner { private IStep<int> Second() => Reads.Read(4); }
            """,
            "Read.cs");

        // act
        var expected = await Observe(inline);
        var actual = await Observe(local);

        // assert
        Assert.Equal(
            walked ? [("Reads.Read", "Steps.cs")] : [("TraceOwner", null), ("Reads.Read", "Steps.cs")],
            expected.Calls);
        Assert.Equal(expected.Outcome, actual.Outcome);
        Assert.Equal(
            walked ? [("Reads.Read", "Read.cs")] : [("TraceOwner", null), ("Reads.Read", "Read.cs")],
            actual.Calls);
        Assert.Equal("4", actual.Outcome[0]);
        Assert.True(actual.ChildOfOwner);

        async Task<((string Name, string? Path)[] Calls, string[] Outcome, bool ChildOfOwner)> Observe(
            CompilationTest test)
        {
            var services = new ServiceCollection();
            services
                .AddFoam()
                .AddInstrumentation(step =>
                {
                    seen.Enqueue((step.Name, step.Location?.Path));
                    return true;
                });
            await using var provider = services.BuildServiceProvider();
            await using var scope = provider.CreateAsyncScope();
            var runtime = provider.GetRequiredService<StepRuntime>();
            var executor = scope.ServiceProvider.GetRequiredService<IStepExecutor>();
            var values = await Invoke(test.Run(), "Shop.TraceOwner", [runtime, executor, walked, compiledRoot]);
            var activities = spans.ToArray();
            var owner = walked ? parent : activities.Single(activity => activity.OperationName == "TraceOwner");
            var child = activities.Single(activity => activity.OperationName == "Reads.Read");
            var names = seen.ToArray();
            Assert.Equal(names.Length, activities.Length);
            seen.Clear();
            spans.Clear();
            return (names, values, child.ParentSpanId == owner.SpanId);
        }

        CompilationTest Trace(string body, string members)
            => new(
                $$"""
                {{(compiledRoot ? "" : "#nullable disable warnings")}}
                using System;
                using System.Threading.Tasks;
                using Foam;
                using static Foam.Flow;
                namespace Shop;
                public static partial class Reads
                {
                    [Step] public sealed partial record Read(int Value)
                    {
                        private int Execute() => Value;
                    }
                }
                [Step] public sealed partial record TraceOwner
                {
                    private IStep<int> Execute() => {{body}};
                    {{members}}
                    public static async Task<string[]> Probe(
                        StepRuntime runtime, IStepExecutor executor, bool walked, bool compiledRoot)
                    {
                        if (Plan.Root.HasCompiledMethod != compiledRoot)
                        {
                            throw new InvalidOperationException("Unexpected root plan execution mode.");
                        }

                        var step = new TraceOwner();
                        var result = walked
                            ? await runtime.RunAsync(Plan.RewriteWithoutCompiledMethods(), step, default)
                            : await executor.ExecuteAsync<int>((IStep<int>)step, default);
                        return [result.Value.ToString(), Plan.Explain()];
                    }
                }
                """,
                withImplementationOutput: true);
    }

    [Fact]
    public async Task Rewrite_Should_KeepThePrivateCallLocation_When_AnotherCallChanges()
    {
        // arrange
        const string probe = """
            public static class ProbeRunner
            {
                public static async Task<string[]> Probe(StepRuntime runtime, PlanVisitor visitor)
                {
                    var rewritten = AddKey.Plan.Rewrite(visitor);
                    var result = await runtime.RunAsync(rewritten, new AddKey(3), default);
                    return [result.Value.ToString()];
                }
            }
            """;
        var inline = Create("Reads.Read(1).Then(_ => Reads.Read(4))", "", declarations: probe);
        var local = Create(
            "Reads.Read(1).Then(_ => Load())",
            "private IStep<int> Load() => Reads.Read(4);",
            declarations: probe);

        // act
        var expected = await Observe(inline);
        var actual = await Observe(local);

        // assert
        Assert.Equal(["Steps.cs", "Steps.cs"], expected.Locations);
        Assert.Equal(expected.Locations, actual.Locations);
        Assert.Equal(["4"], actual.Values);

        async Task<(string?[] Locations, string[] Values)> Observe(CompilationTest test)
        {
            var locations = new List<string?>();
            var services = new ServiceCollection();
            services
                .AddFoam()
                .AddInstrumentation(step =>
                {
                    locations.Add(step.Location?.Path);
                    return true;
                });
            await using var provider = services.BuildServiceProvider();
            var runtime = provider.GetRequiredService<StepRuntime>();
            var values = await Invoke(test.Run(), "Shop.ProbeRunner", [runtime, new RewriteFirstCall()]);
            return (locations.ToArray(), values);
        }
    }

    [Fact]
    public async Task Validate_Should_NameTheOperation_When_ACallInsideAPrivateMethodHasNoContract()
    {
        // arrange
        const string probe = """
            public static class ProbeRunner
            {
                public static Task<string[]> Probe(IServiceProvider services, PlanVisitor visitor)
                {
                    var sites = AddKey.Plan.Rewrite(visitor).Validate(services).UncheckedSteps;
                    return Task.FromResult<string[]>(
                        [.. System.Linq.Enumerable.Select(sites, site => site.StepType.FullName!)]);
                }
            }
            """;
        var inline = Create("Reads.Read(Id)", "", declarations: probe);
        var local = Create("Load()", "private IStep<int> Load() => Reads.Read(Id);", declarations: probe);
        using var services = new ServiceCollection().BuildServiceProvider();

        // act
        var expected = await Invoke(inline.Run(), "Shop.ProbeRunner", [services, new HideCallContract()]);
        var actual = await Invoke(local.Run(), "Shop.ProbeRunner", [services, new HideCallContract()]);

        // assert
        Assert.Equal(["Shop.AddKey"], expected);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("MapError(e => e switch { Missing m => new Denied(m.Id), Denied d => d })", "Denied { Id = -3 }")]
    [InlineData("OrElse(e => e switch { Missing m => Ok(-m.Id), Denied d => Ok(d.Id) })", "3")]
    public async Task Run_Should_ReturnTheHandledOutcome_When_APrivateMethodHandlesDifferentErrors(
        string handler,
        string expected)
    {
        // arrange
        var test = Create(
            "Load(Id)",
            $"private IStep<int> Load(int id) => Reads.Read(id).Then(_ => new Reject(id)).{handler};",
            id: -3,
            declarations: """
            [Step] public sealed partial record Reject(int Id)
            {
                private Result<int> Execute() => Error(new Denied(Id));
            }
            #pragma warning disable CS8509
            """);

        // act
        var values = await Invoke(test.Run());

        // assert
        Assert.Equal([expected, expected], values);
    }

    [Fact]
    public async Task Run_Should_BindEveryArgument_When_ParametersHaveCommonGeneratedNames()
    {
        // arrange
        var test = Create(
            "Load(scope: 2, @class: 4, self: 1, context: 3)",
            """
            private IStep<int> Load(int self, int scope, int context, int @class)
                => Reads.Read(self * 1000 + scope * 100 + context * 10 + @class);
            """);

        // act
        var values = await Invoke(test.Run());

        // assert
        Assert.Equal(["1234", "1234"], values);
    }

    [Theory]
    [InlineData("private IStep<int> Load(int id) => Reads.Read(--id);", "FOAM201")]
    [InlineData("private IStep<int> Load(int id) { var value = id; return Ok(value); }", "FOAM211")]
    [InlineData("private IStep<int> Load(params int[] ids) => Reads.Read(ids[0]);", "FOAM231")]
    public async Task Generate_Should_RejectTheMethod_When_ItsBodyOrParametersCannotBeLowered(
        string method,
        string expected)
    {
        // arrange
        var test = Create("Load(Id)", method);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Contains(diagnostics, issue => issue.Id == expected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_RejectTheGuardedValue_When_APlanDoesNotRunIt(bool local)
    {
        // arrange
        const string body = "Ok(Consume(new Guarded(Id)))";
        const string consume = "private static int Consume(object step) => 0;";
        var test = Create(
            local ? "Load()" : body,
            local ? $"{consume}\nprivate IStep<int> Load() => {body};" : consume,
            declarations: """
            public sealed class WriteScope;
            [Step, Requires<WriteScope>] public sealed partial record Guarded(int Id)
            {
                private int Execute() => Id;
            }
            """);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Contains(diagnostics, static issue => issue.Id == "FOAM205");
    }

    [Theory]
    [InlineData("private IStep<int> Load(int id) => Reads.Read(id);", false)]
    [InlineData(
        "private IStep<int> Load(int id) => Read(id);\nprivate IStep<int> Read(int id) => Reads.Read(id);",
        false)]
    [InlineData("private IStep<int> Load(int id) => Reads.Read(id);", true)]
    public async Task Replace_Should_MatchTheInlineCalls_When_TheOperationCallsAPrivateMethod(
        string method,
        bool separateFile)
    {
        // arrange
        var inline = CreateReplacementProbe("Reads.Read(3)", "", ".In<Operation>()");
        var local = CreateReplacementProbe("Load(3)", separateFile ? "" : method, ".In<Operation>()");
        if (separateFile)
        {
            local.Add($"using Foam; namespace Shop; public partial record Operation {{ {method} }}", "Load.cs");
        }

        // act
        var expected = await Invoke(inline.Run(), "Shop.ProbeRunner");
        var actual = await Invoke(local.Run(), "Shop.ProbeRunner");

        // assert
        Assert.Equal(["replaced 3", "replaced 3"], expected);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(1, "replaced 1, real 2, real 3")]
    [InlineData(2, "real 1, replaced 2, real 3")]
    [InlineData(3, "real 1, real 2, replaced 3")]
    [InlineData(4, "real 1, real 2, real 3")]
    public async Task Replace_Should_MatchTheWrittenCallNumber_When_TheOperationCallsAPrivateMethod(
        int call,
        string trace)
    {
        // arrange
        var scope = $".In<Operation>(call: {call})";
        var inline = CreateReplacementProbe(
            "Reads.Read(1).Then(_ => Reads.Read(2)).Then(_ => Reads.Read(3))",
            "",
            scope);
        var local = CreateReplacementProbe(
            "Reads.Read(1).Then(_ => Load(2)).Then(_ => Reads.Read(3))",
            "private IStep<int> Load(int id) => Reads.Read(id);",
            scope);

        // act
        var expected = await Invoke(inline.Run(), "Shop.ProbeRunner");
        var actual = await Invoke(local.Run(), "Shop.ProbeRunner");

        // assert
        Assert.Equal([trace, trace], expected);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(1, "replaced 1, replaced 2, real 3")]
    [InlineData(2, "real 1, real 2, replaced 3")]
    [InlineData(3, "real 1, real 2, real 3")]
    public async Task Replace_Should_CountTheSameWrittenCallOnce_When_ThePrivateMethodRunsTwice(int call, string trace)
    {
        // arrange
        var scope = $".In<Operation>(call: {call})";
        var inline = CreateReplacementProbe(
            "ForEach(new[] { 1, 2 }, id => Reads.Read(id)).Then(_ => Reads.Read(3))",
            "",
            scope);
        var local = CreateReplacementProbe(
            "Load(1).Then(_ => Load(2)).Then(_ => Reads.Read(3))",
            "private IStep<int> Load(int id) => Reads.Read(id);",
            scope);

        // act
        var expected = await Invoke(inline.Run(), "Shop.ProbeRunner");
        var actual = await Invoke(local.Run(), "Shop.ProbeRunner");

        // assert
        Assert.Equal([trace, trace], expected);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(1, "replaced 1, replaced 2, real 3, real 1, real 2, real 3")]
    [InlineData(2, "real 1, real 2, replaced 3, real 1, real 2, real 3")]
    public async Task Replace_Should_MatchTheClosedOperationAndWrittenCall_When_AHelperHasTwoConstructions(
        int call,
        string trace)
    {
        // arrange
        var scope = $".In<Operation<int>>(call: {call})";
        var inline = CreateReplacementProbe(
            "ForEach(new[] { 1, 2 }, id => Reads.Read(id)).Then(_ => Reads.Read(3)).Then(_ => Child)",
            "",
            scope,
            generic: true);
        var local = CreateReplacementProbe(
            "Load<T>(1).Then(_ => Load<long>(2)).Then(_ => Reads.Read(3)).Then(_ => Child)",
            """
            private IStep<int> Load<TValue>(int id) => Read<TValue>(id);
            private IStep<int> Read<TValue>(int id) => Reads.Read(id);
            internal static void BuildInnerFirst()
            {
                _ = __FoamStep_Read<long>.__FoamSharedPlan;
                _ = __FoamStep_Read<T>.__FoamSharedPlan;
            }
            """,
            scope,
            generic: true,
            buildInnerFirst: true);

        // act
        var expected = await Invoke(inline.Run(), "Shop.ProbeRunner");
        var actual = await Invoke(local.Run(), "Shop.ProbeRunner");

        // assert
        Assert.Equal([trace, trace], expected);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task Replace_Should_MatchTheClosedOperation_When_ThePrivateMethodBelongsToAGenericOperation()
    {
        // arrange
        const string scope = ".In<Operation<int>>()";
        var inline = CreateReplacementProbe("Reads.Read(3).Then(_ => Child)", "", scope, generic: true);
        var local = CreateReplacementProbe(
            "Load(3).Then(_ => Child)",
            "private IStep<int> Load(int id) => Reads.Read(id);",
            scope,
            generic: true);

        // act
        var expected = await Invoke(inline.Run(), "Shop.ProbeRunner");
        var actual = await Invoke(local.Run(), "Shop.ProbeRunner");

        // assert
        Assert.Equal(["replaced 3, real 3", "replaced 3, real 3"], expected);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replace_Should_UseTheClosedCaller_When_TheInnermostPlansAreBuiltFirst(bool generic)
    {
        // arrange
        const string methods = """
            private IStep<int> First() => Second();
            private IStep<int> Second() => Third();
            private IStep<int> Third() => Reads.Read(3);
            internal static void BuildInnerFirst()
            {
                _ = __FoamStep_Third.__FoamSharedPlan;
                _ = __FoamStep_Second.__FoamSharedPlan;
            }
            """;
        var scope = generic ? ".In<Operation<int>>()" : ".In<Operation>()";
        var inline = CreateReplacementProbe(
            generic ? "Reads.Read(3).Then(_ => Child)" : "Reads.Read(3)",
            "",
            scope,
            generic: generic);
        var local = CreateReplacementProbe(
            generic ? "First().Then(_ => Child)" : "First()",
            methods,
            scope,
            generic: generic,
            buildInnerFirst: true);

        // act
        var expected = await Invoke(inline.Run(), "Shop.ProbeRunner");
        var actual = await Invoke(local.Run(), "Shop.ProbeRunner");

        // assert
        var trace = generic ? "replaced 3, real 3" : "replaced 3";
        Assert.Equal([trace, trace], expected);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(".In<Operation>()", "replaced 3, real 3")]
    [InlineData("", "replaced 3, replaced 3")]
    public async Task Replace_Should_RespectTheNamedOperation_When_TwoOperationsCallTheSameStep(
        string scope,
        string trace)
    {
        // arrange
        var inline = CreateReplacementProbe("Reads.Read(3)", "", scope, twoOperations: true);
        var local = CreateReplacementProbe(
            "Load(3)",
            "private IStep<int> Load(int id) => Reads.Read(id);",
            scope,
            twoOperations: true);

        // act
        var expected = await Invoke(inline.Run(), "Shop.ProbeRunner");
        var actual = await Invoke(local.Run(), "Shop.ProbeRunner");

        // assert
        Assert.Equal([trace, trace], expected);
        Assert.Equal(expected, actual);
    }

    private static CompilationTest CreateReplacementProbe(
        string body,
        string members,
        string scope,
        bool generic = false,
        bool twoOperations = false,
        bool buildInnerFirst = false)
    {
        const string operation = "[Step] public sealed partial record";
        var owner = generic ? "Operation<T>(IStep<T> Child)" : "Operation";
        var type = generic ? "Operation<int>" : "Operation";
        var initialize = buildInnerFirst ? $"{type}.BuildInnerFirst();" : "";
        var value = generic ? "T" : "int";
        var request = generic ? "new Operation<int>(Ok(0))" : "new Operation()";
        var second = twoOperations
            ? $$"""
                {{operation}} Other
                {
                    private IStep<int> Execute() => {{body}};
                    {{members}}
                }
                """
            : "";
        var runSecond =
            generic ? "await Run(runtime, Operation<string>.Plan, new Operation<string>(Ok(\"\")), walked);"
            : twoOperations ? "await Run(runtime, Other.Plan, new Other(), walked);" : "";
        return new CompilationTest(
            $$"""
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            namespace Shop;
            public static partial class Reads
            {
                internal static readonly List<string> Trace = new();
                [Step] public sealed partial record Read(int Id)
                {
                    private int Execute() { Trace.Add($"real {Id}"); return Id; }
                }
            }
            {{operation}} {{owner}}
            {
                private IStep<{{value}}> Execute() => {{body}};
                {{members}}
            }
            {{second}}
            public static class ProbeRunner
            {
                public static async Task<string[]> Probe()
                    => [await RunMode(false), await RunMode(true)];

                private static async Task<string> RunMode(bool walked)
                {
                    Reads.Trace.Clear();
                    {{initialize}}
                    var runtime = new StepRuntime(Reads.Read.Replace((step, _) =>
                    {
                        Reads.Trace.Add($"replaced {step.Id}");
                        return new(step.Id);
                    }){{scope}});
                    await Run(runtime, {{type}}.Plan, {{request}}, walked);
                    {{runSecond}}
                    return string.Join(", ", Reads.Trace);
                }

                private static async Task Run<TRoot, T>(
                    StepRuntime runtime, Plan<TRoot, T> plan, TRoot step, bool walked)
                    where TRoot : IStep<T>
                {
                    var selected = walked ? plan.RewriteWithoutCompiledMethods() : plan;
                    if (selected.Root.HasCompiledMethod == walked)
                    {
                        throw new InvalidOperationException("Unexpected root plan execution mode.");
                    }

                    await runtime.RunAsync(selected, step, default);
                }
            }
            """,
            withImplementationOutput: true);
    }

    private static CompilationTest Create(
        string body,
        string members,
        int id = 3,
        string owner = "public sealed partial record AddKey",
        string declarations = "")
        => new(
            $$"""
            using System;
            using System.Threading.Tasks;
            using Foam;
            using Foam.Resilience;
            using static Foam.Flow;
            namespace Shop;
            public sealed record Missing(int Id);
            public sealed record Denied(int Id);
            public static partial class Reads
            {
                [Step] public sealed partial record Read(int Id)
                {
                    private Result<int> Execute() => Id < 0 ? Error(new Missing(Id)) : Ok(Id);
                }
            }
            public static partial class Operators
            {
                [Step] public sealed partial record Wrap<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
            }
            {{declarations}}
            [Step] {{owner}}(int Id)
            {
                {{members}}
                private IStep<int> Execute() => {{body}};
                public static async Task<string[]> Probe()
                {
                    var runtime = StepRuntime.Default;
                    var compiled = await runtime.RunAsync(Plan, new AddKey({{id}}), default);
                    var walked = await runtime.RunAsync(Plan.RewriteWithoutCompiledMethods(), new AddKey({{id}}), default);
                    return [Show(compiled), Show(walked)];
                }
                private static string Show(Foam.Result<int> result)
                    => result.IsOk ? result.Value.ToString() : result.Error.Value.ToString()!;
            }
            """,
            withResilience: true,
            withImplementationOutput: true);

    private sealed class RewriteFirstCall : PlanVisitor
    {
        protected override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
            => node.Plan is null && node.CallNumber == 1
                ? PlanNode.CallAsync<TRoot, TStep, TResult>(
                    node.Create,
                    node.ParametersRead,
                    node.Contract,
                    node.DeclaredErrors,
                    node.Location,
                    node.CallNumber)
                : node;
    }

    private sealed class HideCallContract : PlanVisitor
    {
        protected override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
            => node.Plan is { } plan
                ? node.Update(VisitAndConvert(plan))
                : PlanNode.CallAsync<TRoot, TStep, TResult>(node.Create, node.ParametersRead, location: node.Location);
    }

    private static async Task<string[]> Invoke(
        RunResult run,
        string typeName = "Shop.AddKey",
        object?[]? arguments = null)
    {
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        using var stream = new MemoryStream();
        var result = run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join('\n', result.Diagnostics));
        stream.Position = 0;
        var loader = new AssemblyLoadContext(nameof(PrivateCompositionTests), isCollectible: true);
        try
        {
            var type = loader.LoadFromStream(stream).GetType(typeName)!;
            return await (Task<string[]>)type.GetMethod("Probe")!.Invoke(null, arguments)!;
        }
        finally
        {
            loader.Unload();
        }
    }
}
