using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.Analyzers.Tests;

public sealed class PrivateStepTests
{
    private const string Header = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;
        using static Shop.Steps;
        namespace Shop;
        public sealed record Missing(int Id);
        public sealed record Denied(int Id);
        [Step] public sealed partial record Load(int Value) { private int Execute() => Value; }
        """;

    [Theory]
    [InlineData("from id in Load(Id) from result in Create(value: id) select result", 7)]
    [InlineData("Load(Id).Then(Create)", 7)]
    [InlineData("Load(Id).Do(value => Check(value)).Then(value => Create(value))", 7)]
    [InlineData("from id in Load(Id) where Check(id) select id", 3)]
    [InlineData("ForEach(new[] { Id }, value => Create(value)).Map(items => items[0])", 7)]
    [InlineData("WhenAll(Create(Id), Load(2)).Map((result, loaded) => result + loaded)", 9)]
    [InlineData("Id > 0 ? Ok(Create()) : Ok(0)", 6)]
    public async Task Generate_Should_RunPrivateLeaves_When_ACompositionCallsThem(string execute, int expected)
    {
        // arrange
        var test = Create(
            $$"""
            [Step] public sealed partial record AddKey(int Id)
            {
                private IStep<int> Execute() => {{execute}};

                private IStep<int> Create(int value = 2) => Step(() => value + Id + 1);
                private static IStep<Unit> Check(int value) { return Step(() => { ArgumentOutOfRangeException.ThrowIfNegative(value); }); }
                private static IStep<int> Unused() => Step(() => 5);

                public static async Task<int[]> Probe()
                {
                    var step = new AddKey(3);
                    var runtime = StepRuntime.Default;
                    return [
                        (await runtime.RunAsync(Plan, step, default)).Value,
                        (await runtime.RunAsync(Plan.RewriteWithoutCompiledMethods(), step, default)).Value
                    ];
                }
            }
            """);

        // act
        var generated = test.Run();
        var values = await Invoke<int[]>(generated);

        // assert
        Assert.Equal([expected, expected], values);
        var type = generated.Output.GetTypeByMetadataName("Shop.AddKey")!;
        Assert.All(
            new[] { "Create", "Check", "Unused" },
            name =>
            {
                var nested = Assert.Single(type.GetTypeMembers("__FoamStep_" + name));
                Assert.Equal(Accessibility.Private, nested.DeclaredAccessibility);
                Assert.True(nested.IsReadOnly);
                Assert.Empty(nested.GetTypeMembers("Error"));
                Assert.Empty(nested.GetMembers("Replace"));
            });
        Assert.Empty(generated.Output.GetTypeByMetadataName("Shop.Steps")!.GetMembers("Create"));
    }

    [Theory]
    [InlineData("() => Id < 0 ? Error(new Missing(Id)) : Ok(Id)", "Missing")]
    [InlineData("() => Id switch { < 0 => Error(new Missing(Id)), _ => Ok(Id) }", "Missing")]
    [InlineData("() => { if (Id < 0) { return Error(new Missing(Id)); } return Ok(Id); }", "Missing")]
    [InlineData("() => Task.FromResult(Id < 0 ? Error(new Missing(Id)) : Ok(Id))", "Missing")]
    [InlineData(
        "() => Id switch { < 0 => Error(new Missing(Id)), 0 => Error(new Denied(Id)), _ => Ok(Id) }",
        "Denied,Missing")]
    [InlineData("() => Ok(Id)", "")]
    public void Generate_Should_IncludeErrorsInTheOperation_When_ThePrivateLeafCanFail(string lambda, string errors)
    {
        // arrange
        var test = Create(
            $$"""
            [Step] public sealed partial record AddKey(int Id)
            {
                private IStep<int> Execute() => Create();
                private IStep<int> Create() => Step({{lambda}});
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(errors, ErrorNames(run.Output, "AddKey"));
    }

    [Fact]
    public async Task Generate_Should_NotDeclareAnError_When_ThePrivateStepReturnsAFailureAsItsValue()
    {
        // arrange
        var test = Create(
            """
            [Step] public sealed partial record AddKey
            {
                private IStep<Failure> Execute() => Create();
                private static IStep<Failure> Create() => Step(() => Error(new Missing(7)));

                public static async Task<int> Probe()
                    => ((Missing)(await new AddKey().RunAsync(default)).Value.Value).Id;
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(ErrorNames(run.Output, "AddKey"));
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(7, await Invoke<int>(run));
    }

    [Theory]
    [InlineData("Create().OrElse(failure => failure switch { Missing => Ok(0), _ => failure })", "")]
    [InlineData(
        "Create().MapError(failure => failure switch { Missing e => new Denied(e.Id), _ => failure })",
        "Denied")]
    [InlineData("Create().Then(_ => Again())", "Missing")]
    public void Generate_Should_ApplyRecoveryAndDeduplicate_When_PrivateLeavesShareAnError(string body, string errors)
    {
        // arrange
        var test = Create(
            $$"""
            [Step] public sealed partial record AddKey(int Id)
            {
                private IStep<int> Execute() => {{body}};
                private IStep<int> Create() => Step(() => Id < 0 ? Error(new Missing(Id)) : Ok(Id));
                private IStep<int> Again() => Step(() => Id < 0 ? Error(new Missing(Id)) : Ok(Id));
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(errors, ErrorNames(run.Output, "AddKey"));
    }

    [Theory]
    [InlineData("Error(store.MapError())", true)]
    [InlineData("Error<Missing>(store.MapError())", false)]
    public async Task Generate_Should_RequireAKnownErrorType_When_TheErrorValueIsGenerated(
        string failure,
        bool rejected)
    {
        // arrange
        var test = Create(
            $$"""
            public sealed class Store;
            [Step] public sealed partial record AddKey(bool Bad)
            {
                private IStep<int> Execute() => Create();
                private IStep<int> Create() => Step(async (IGeneratedLoader loader, Store store, CancellationToken ct)
                    => Bad ? {{failure}} : Ok(await loader.LoadAsync(ct)));

                public static Task<string[]> Probe() => Observer.Run();
            }
            [Step] public sealed partial record Existing(bool Bad)
            {
                private async Task<Result<int>> Execute(IGeneratedLoader loader, Store store, CancellationToken ct)
                    => Bad ? {{failure}} : Ok(await loader.LoadAsync(ct));
            }
            """);
        var extra = """
            #nullable enable
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using Foam;
            namespace Shop;
            public interface IGeneratedLoader { Task<int> LoadAsync(CancellationToken ct); }
            public static class Extensions { public static Missing MapError(this Store store) => new(5); }
            public sealed class Loader : IGeneratedLoader { public Task<int> LoadAsync(CancellationToken ct) => Task.FromResult(42); }
            public sealed class Services : IServiceProvider
            {
                public object? GetService(Type type) => type == typeof(IGeneratedLoader) ? new Loader() : type == typeof(Store) ? new Store() : null;
            }
            public static class Observer
            {
                public static async Task<string[]> Run()
                {
                    var runtime = StepRuntime.Default;
                    var context = runtime.CreateContext(new Services());
                    var first = await runtime.RunAsync(AddKey.Plan, new AddKey(false), context);
                    var next = await runtime.RunAsync(Existing.Plan, new Existing(false), context);
                    var failure = await runtime.RunAsync(AddKey.Plan, new AddKey(true), context);
                    return [first.Value.ToString(), next.Value.ToString(), failure.Error.Value.ToString()!,
                        AddKey.Plan.Explain(), Existing.Plan.Explain()];
                }
            }
            """;
        if (rejected)
        {
            extra =
                extra[..extra.IndexOf("public static class Observer", StringComparison.Ordinal)]
                + "public static class Observer { public static Task<string[]> Run() => Task.FromResult(Array.Empty<string>()); }";
        }

        // act
        var run = RunWithCompanion(test, extra);

        // assert
        if (rejected)
        {
            Assert.Equal(["FOAM505", "FOAM505"], run.GeneratorDiagnostics.Select(d => d.Id));
            Assert.All(run.GeneratorDiagnostics, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
            var input = test.Compilation.SyntaxTrees.Single().GetText(TestContext.Current.CancellationToken);
            Assert.Contains(
                run.GeneratorDiagnostics,
                diagnostic => input.ToString(diagnostic.Location.SourceSpan) == failure);
        }
        else
        {
            Assert.Equal("Missing", ErrorNames(run.Output, "AddKey"));
            Assert.Equal("Missing", ErrorNames(run.Output, "Existing"));
            var values = await Invoke<string[]>(run);
            Assert.Equal(["42", "42", "Missing { Id = 5 }"], values[..3]);
            Assert.Equal(ServiceNames(values[3]), ServiceNames(values[4]));
            Assert.Equal(["IGeneratedLoader", "Store"], ServiceNames(values[3]));
            Assert.All(values[3..], plan => Assert.Contains("can fail with: Missing", plan));
            var implementations = string.Join('\n', run.Result.GeneratedSources.Select(s => s.SourceText.ToString()));
            Assert.Contains("context.Get<IGeneratedLoader, __FoamStep_Create>", implementations);
            Assert.Contains("context.Get<IGeneratedLoader, global::Shop.Existing>", implementations);
        }
    }

    [Theory]
    [InlineData("return value < 0 ? Error(new Missing(value)) : Ok(value);")]
    [InlineData("return value switch { < 0 => Error(new Missing(value)), _ => Ok(value) };")]
    [InlineData("if (value < 0) { return Error(new Missing(value)); } return Ok(value);")]
    [InlineData("return Task.FromResult(value < 0 ? Error(new Missing(value)) : Ok(value));")]
    public async Task Generate_Should_KeepTheRestOfThePlan_When_ThePrivateLambdaHasAnAuthoredError(string body)
    {
        // arrange
        var test = Create(
            $$"""
            [Step] public sealed partial record AddKey(int Id)
            {
                private IStep<int> Execute() => Load(Id).Then(value => Create(value));
                private IStep<int> Create(int value) => Step(() =>
                {
                    _ = Unknown;
                    {{body}}
                });
            }
            """);

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal("Missing", ErrorNames(run.Output, "AddKey"));
        Assert.Equal(
            ["CS0103"],
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.Id));
        Assert.Contains(run.Result.GeneratedSources, file => file.HintName == "Foam.Leaf.Shop.Load.g.cs");
        Assert.Contains(run.Result.GeneratedSources, file => file.HintName == "Foam.PlanNodes.Shop.AddKey.0.g.cs");
    }

    [Theory]
    [InlineData("() => 3")]
    [InlineData("() => Ok(3)")]
    [InlineData("() => Task.FromResult(3)")]
    [InlineData("() => Task.FromResult(Ok(3))")]
    [InlineData("() => ValueTask.FromResult(3)")]
    [InlineData("() => ValueTask.FromResult(Ok(3))")]
    [InlineData("async () => { await Task.Yield(); return 3; }")]
    [InlineData("async Task<Result<int>> () => { await Task.Yield(); return Ok(3); }")]
    public async Task Generate_Should_RunTheOriginalBody_When_ThePrivateStepUsesAValueForm(string lambda)
    {
        // arrange
        var test = Create(
            $$"""
            [Step] public sealed partial record AddKey
            {
                private IStep<int> Execute() => Create();
                private static IStep<int> Create() => Step({{lambda}});
                public static async Task<int> Probe() => (await new AddKey().RunAsync(default)).Value;
            }
            """);

        // act
        var value = await Invoke<int>(test.Run());

        // assert
        Assert.Equal(3, value);
    }

    [Theory]
    [InlineData("() => { }")]
    [InlineData("() => Task.CompletedTask")]
    [InlineData("() => ValueTask.CompletedTask")]
    public async Task Generate_Should_ContinueWithUnit_When_ThePrivateStepReturnsNothing(string lambda)
    {
        // arrange
        var test = Create(
            $$"""
            [Step] public sealed partial record AddKey
            {
                private IStep<int> Execute() => Create().Then(_ => Ok(3));
                private static IStep<Unit> Create() => Step({{lambda}});
                public static async Task<int> Probe() => (await new AddKey().RunAsync(default)).Value;
            }
            """);

        // act
        var value = await Invoke<int>(test.Run());

        // assert
        Assert.Equal(3, value);
    }

    [Fact]
    public async Task Generate_Should_AllowNull_When_ThePrivateStepDeclaresANullableValue()
    {
        // arrange
        var test = Create(
            """
            [Step] public sealed partial record AddKey
            {
                private IStep<string?> Execute() => Create();
                private static IStep<string?> Create() => Step(() => Ok((string?)null));
                public static async Task<string?> Probe() => (await new AddKey().RunAsync(default)).Value;
            }
            """);

        // act
        var value = await Invoke<string?>(test.Run());

        // assert
        Assert.Null(value);
    }

    [Fact]
    public async Task Generate_Should_RunTheLambdaForEachAttempt_When_ThePrivateStepIsRetried()
    {
        // arrange
        var test = new CompilationTest(
            "using Foam.Resilience;\n"
                + Header
                + "\n"
                + """
                [Step] public sealed partial record AddKey
                {
                    private IStep<int> Execute() => Create().Retry(Schedule.On<Missing>(Schedule.Recurs(1)));
                    private static IStep<int> Create() => Step((Counter counter) =>
                        ++counter.Count == 1 ? Error(new Missing(0)) : Ok(counter.Count));

                    public static async Task<int[]> Probe()
                    {
                        var step = new AddKey();
                        var runtime = StepRuntime.Default;
                        return [
                            (await runtime.RunAsync(Plan, step, runtime.CreateContext(new Counter()))).Value,
                            (await runtime.RunAsync(Plan.RewriteWithoutCompiledMethods(), step,
                                runtime.CreateContext(new Counter()))).Value
                        ];
                    }
                }
                public sealed class Counter : IServiceProvider
                {
                    public int Count { get; set; }
                    public object? GetService(Type service) => service == typeof(Counter) ? this : null;
                }
                """,
            withResilience: true,
            withImplementationOutput: true);

        // act
        var values = await Invoke<int[]>(test.Run());

        // assert
        Assert.Equal([2, 2], values);
    }

    [Fact]
    public void Generate_Should_ExportOnlyTheComposition_When_ASecondProjectCallsTheOperation()
    {
        // arrange
        var library = Create(
                """
                [Step] public sealed partial record AddKey(int Id)
                {
                    private IStep<int> Execute() => Create();
                    private IStep<int> Create() => Step(() => Id < 0 ? Error(new Missing(Id)) : Ok(Id));
                }
                """)
            .Run();
        library.AssertValid();
        var test = new CompilationTest(
            """
            using Foam;
            namespace Caller;
            [Step] public sealed partial record ReadKey(int Id)
            {
                private IStep<int> Execute() => Shop.Steps.AddKey(Id);
            }
            """,
            name: "Caller",
            reference: library.EmitReference(),
            withImplementationOutput: true);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal("Missing", ErrorNames(run.Output, "ReadKey", "Caller"));
        Assert.Empty(run.Output.GetTypeByMetadataName("Shop.Steps")!.GetMembers("Create"));
    }

    [Fact]
    public void Generate_Should_NotLinkAPrivateCall_When_ACompositionHasTheSameDisplayName()
    {
        // arrange
        var test = Create(
            """
            [Step] public sealed partial record AddKey<T>(IStep<T> Next)
            {
                private IStep<T> Execute() => Create().Then(_ => Next);
                private static IStep<Unit> Create() => Step(() => Ok());
            }
            [Step] public sealed partial record UseKey
            {
                private IStep<int> Execute() => global::Shop.Steps.AddKey(global::Shop.AddKey.Steps.Create());
            }
            """);
        test.Add(
            """
            using Foam;
            using static Foam.Flow;
            namespace Shop.AddKey;
            [Step] public sealed partial record Create
            {
                private IStep<int> Execute() => Ok(42);
            }
            """,
            "Other.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(run.Output.GetTypeByMetadataName("Shop.AddKey`1")!.GetTypeMembers("Error"));
    }

    [Theory]
    [InlineData("Error(new Hidden())", "FOAM222")]
    [InlineData("Error(2)", "FOAM311")]
    [InlineData("Error<object>(new Missing(1))", "FOAM302")]
    public async Task Analyze_Should_RejectAnInvalidPrivateError_When_ItWouldEnterTheOperationUnion(
        string error,
        string diagnostic)
    {
        // arrange
        var test = Create(
            $$"""
            [Step] public sealed partial record AddKey(bool Bad)
            {
                private IStep<int> Execute() => Create();
                private IStep<int> Create() => Step(() => Bad ? {{error}} : Ok(1));
                private sealed record Hidden;
            }
            """);

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Contains(await run.AnalyzeAsync(), found => found.Id == diagnostic);
    }

    [Fact]
    public void Generate_Should_IgnoreTheMethod_When_StepIsADifferentFactory()
    {
        // arrange
        var test = Create(
            """
            [Step] public sealed partial record AddKey
            {
                private IStep<int> Execute() => Load(1);
                private static IStep<int> Foreign() => Step(() => 2);
                private static IStep<int> Step(Func<int> body) => Ok(body());
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(
            run.Output.GetTypeByMetadataName("Shop.AddKey")!
                .GetTypeMembers()
                .Where(type => type.Name.StartsWith("__FoamStep_", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Generate_Should_UseTheDeclaredValueType_When_AnotherGeneratorSuppliesIt()
    {
        // arrange
        var test = Create(
            """
            [Step] public sealed partial record AddKey
            {
                private IStep<GeneratedValue> Execute() => Create();
                private static IStep<GeneratedValue> Create() => Step(() => Ok(new GeneratedValue(42)));

                public static async Task<int[]> Probe() =>
                    [(await new AddKey().RunAsync(default)).Value.Id, (await new Existing().RunAsync(default)).Value.Id];
            }
            [Step] public sealed partial record Existing
            {
                private Result<GeneratedValue> Execute() => Ok(new GeneratedValue(42));
            }
            """);

        // act
        var run = RunWithCompanion(test, "namespace Shop; public sealed record GeneratedValue(int Id);");
        var values = await Invoke<int[]>(run);

        // assert
        Assert.Equal([42, 42], values);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_DescribeAndTraceOneCall_When_RunningThePrivateLeaf(bool walked)
    {
        // arrange
        var test = Create(
            """
            [Step] public sealed partial record AddKey
            {
                private IStep<int> Execute() => Create();
                private static IStep<int> Create() => Step(() => 4);

                public static async Task<string> Probe(StepRuntime runtime, bool walked)
                {
                    var plan = walked ? Plan.RewriteWithoutCompiledMethods() : Plan;
                    var result = await runtime.RunAsync(plan, new AddKey(), default);
                    return result.Value + "\n" + plan.Explain();
                }
            }
            """);
        var services = new ServiceCollection();
        services.AddFoam().AddInstrumentation(static _ => true);
        await using var provider = services.BuildServiceProvider();
        var runtime = provider.GetRequiredService<StepRuntime>();
        var calls = new ConcurrentQueue<Activity>();
        using var activities = new ActivityListener
        {
            ShouldListenTo = static source => source.Name == "ChilliCream.Foam",
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (activity.GetTagItem("foam.step.type") is "Shop.AddKey.Create")
                {
                    calls.Enqueue(activity);
                }
            }
        };
        ActivitySource.AddActivityListener(activities);

        // act
        var plan = await Invoke<string>(test.Run(), [runtime, walked]);

        // assert
        Assert.StartsWith("4\n", plan.ReplaceLineEndings("\n"));
        Assert.Equal(2, plan.Split("AddKey.Create", StringSplitOptions.None).Length);
        Assert.Single(calls);
    }

    private static string[] ServiceNames(string plan)
        => plan.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("services: ", StringComparison.Ordinal))
            .SelectMany(line => line["services: ".Length..].Split(", "))
            .Distinct()
            .Order()
            .ToArray();

    private static string ErrorNames(Compilation output, string owner, string ns = "Shop")
    {
        var type = output.GetTypeByMetadataName(ns + "." + owner)!;
        var error = type.GetTypeMembers("Error").SingleOrDefault();
        return error is null
            ? ""
            : string.Join(',', error.GetUnionCaseFactories().Select(method => method.Parameters[0].Type.Name).Order());
    }

    private static async Task<T> Invoke<T>(RunResult run, object?[]? arguments = null)
    {
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        using var stream = new MemoryStream();
        var emitted = run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        stream.Position = 0;
        var load = new AssemblyLoadContext(nameof(PrivateStepTests), isCollectible: true);
        try
        {
            var type = load.LoadFromStream(stream).GetType("Shop.AddKey")!;
            return await (Task<T>)type.GetMethod("Probe")!.Invoke(null, arguments)!;
        }
        finally
        {
            load.Unload();
        }
    }

    [Fact]
    public async Task Analyze_Should_RejectAnUnreadableResult_When_AnotherGeneratorSuppliesTheAwaitedMethod()
    {
        // arrange
        var test = Create(
            """
            public partial interface IGenerated;
            [Step] public sealed partial record AddKey
            {
                private IStep<Unit> Execute() => Save();
                private IStep<Unit> Save() => Step(async (IGenerated g) => await g.SaveAsync());
            }
            """);
        const string companion = """
            using System.Threading.Tasks;
            using Foam;
            namespace Shop;
            public partial interface IGenerated { Task<Result<Unit>> SaveAsync(); }
            """;

        // act
        var run = RunWithCompanion(test, companion);
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM301", issue.Id);
        Assert.Equal(DiagnosticSeverity.Error, issue.Severity);
        Assert.Equal(
            "await g.SaveAsync()",
            issue
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(issue.Location.SourceSpan));
    }

    [Fact]
    public async Task Analyze_Should_RejectTheProvisionalErrorType_When_AnotherGeneratorChangesOverloadResolution()
    {
        // arrange
        var test = Create(
            """
            [Step] public sealed partial record AddKey
            {
                private IStep<int> Execute() => Save();
                private IStep<int> Save() => Step(Result<int> () => Flow.Error(Map(1)));
                private static Missing Map(long id) => new((int)id);
            }
            """);
        const string companion = """
            namespace Shop;
            public sealed partial record AddKey { private static Denied Map(int id) => new(id); }
            """;

        // act
        var run = RunWithCompanion(test, companion);
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal("Missing", ErrorNames(run.Output, "AddKey"));
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM302", issue.Id);
        Assert.Contains("Shop.AddKey.Save", issue.GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(OpaqueGeneratedOutcomes))]
    public async Task Analyze_Should_OnlyRejectTheUnreadableOutcome_When_FinalBindingChangesThePrivateCallback(
        string value,
        string lambda,
        string authored,
        string generated,
        bool recovery)
    {
        // arrange
        var execute =
            "Create()"
            + (
                recovery
                    ? value == "Unit"
                        ? ".OrElse(_ => Ok())"
                        : ".OrElse(_ => Ok(0))"
                    : "");
        var test = Create(
            authored
                + $$"""
                [Step] public sealed partial record AddKey
                {
                    private IStep<{{value}}> Execute() => {{execute}};
                    private IStep<{{value}}> Create() => Step({{lambda}});
                }
                """);
        var companion = "using System.Threading.Tasks; using Foam; namespace Shop; " + generated;

        // act
        var run = RunWithCompanion(test, companion);
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal("FOAM301", Assert.Single(issues).Id);
        run.AssertValid();
    }

    public static TheoryData<string, string, string, string, bool> OpaqueGeneratedOutcomes()
    {
        var cases = new TheoryData<string, string, string, string, bool>();
        foreach (var recovery in new[] { false, true })
        {
            cases.Add(
                "Unit",
                "() => Gen.Save()",
                "",
                "public static class Gen { public static Result<Unit> Save() => Flow.Error(new Missing(1)); }",
                recovery);
            cases.Add(
                "Unit",
                "() => Gen.Save()",
                "",
                "public static class Gen { public static Task<Result<Unit>> Save() => Task.FromResult<Result<Unit>>(Flow.Error(new Missing(1))); }",
                recovery);
            cases.Add(
                "Unit",
                "() => Gen.Save()",
                "",
                "public static class Gen { public static ValueTask<Result<Unit>> Save() => new(Flow.Error(new Missing(1))); }",
                recovery);
            cases.Add(
                "int",
                "() => Gen.Save()",
                "",
                "public static class Gen { public static Result<int> Save() => Flow.Error(new Missing(1)); }",
                recovery);
            cases.Add(
                "Unit",
                "async () => await Gen.SaveAsync()",
                "",
                "public static class Gen { public static Task<Result<Unit>> SaveAsync() => Task.FromResult<Result<Unit>>(Flow.Error(new Missing(1))); }",
                recovery);
            cases.Add(
                "Unit",
                "Result<Unit> () => Gen.Save()",
                "",
                "public static class Gen { public static Result<Unit> Save() => Flow.Error(new Missing(1)); }",
                recovery);
            cases.Add(
                "Unit",
                "() => new Api().Save()",
                "public sealed partial class Api; public static class ApiExtensions { public static void Save(this Api api) { } }\n",
                "public sealed partial class Api { public Result<Unit> Save() => Flow.Error(new Missing(1)); }",
                recovery);
            cases.Add(
                "int",
                "() => new Api().Save()",
                "public sealed partial class Api; public static class ApiExtensions { public static int Save(this Api api) => 1; }\n",
                "public sealed partial class Api { public Result<int> Save() => Flow.Error(new Missing(1)); }",
                recovery);
            cases.Add(
                "Unit",
                "() => Gen.Try() ?? Error(new Missing(1))",
                "",
                "public static class Gen { public static Result<Unit>? Try() => null; }",
                recovery);
        }
        return cases;
    }

    private const string QuerySource = "true ? new Left() : new Right()";
    private const string TypedFrom =
        "(from int first in new[] { 1 } from int id in " + QuerySource + " select id).Single()";
    private const string QueryTypes = """
        public sealed class Left : System.Collections.Generic.List<int>;
        public sealed partial class Right : System.Collections.Generic.List<int>;
        """;
    private const string QueryCompanion = """
        namespace Shop;
        public sealed partial class Right
        {
            public static implicit operator Right(Left _) => new() { 7 };
        }
        """;

    [Fact]
    public async Task Run_Should_PreserveTheLeafError_When_AQuerySourceInThePrivateCallbackHasNoInitialType()
    {
        // arrange
        const string body = "{ var missing = " + TypedFrom + "; return Error(new Missing(missing)); }";
        var test = new CompilationTest(
            "using System.Linq;\n"
                + Header
                + "\n"
                + QueryTypes
                + $$"""

                [Step] public sealed partial record ReadData
                {
                    private Result<int> Execute() {{body}}
                }
                [Step] public sealed partial record AddKey
                {
                    private IStep<int> Execute() => Create();
                    private static IStep<int> Create() => Step(Result<int> () => {{body}});

                    public static async Task<int[]> Probe()
                    {
                        var runtime = StepRuntime.Default;
                        var leaf = await runtime.RunAsync(ReadData.Plan, new ReadData(), default);
                        var callback = await runtime.RunAsync(Plan, new AddKey(), default);
                        return [((Missing)leaf.Error.Value).Id, ((Missing)callback.Error.Value).Id];
                    }
                }
                """,
            withImplementationOutput: true);

        // act
        var run = RunWithCompanion(test, QueryCompanion);
        var errors = await Invoke<int[]>(run);

        // assert
        var token = TestContext.Current.CancellationToken;
        var tree = run.Input.SyntaxTrees.Single();
        var model = run.Input.GetSemanticModel(tree);
        var sourceTypes = tree.GetRoot(token)
            .DescendantNodes()
            .OfType<FromClauseSyntax>()
            .Where(from => from.Identifier.ValueText == "id")
            .Select(from => model.GetTypeInfo(from.Expression, token).Type);
        Assert.Equal([null, null], sourceTypes);
        Assert.Equal([7, 7], errors);
        Assert.Equal("Missing", ErrorNames(run.Output, "ReadData"));
        Assert.Equal("Missing", ErrorNames(run.Output, "AddKey"));
    }

    [Fact]
    public async Task Generate_Should_RejectOnlyThePlan_When_AQuerySourceInExecuteHasNoInitialType()
    {
        // arrange
        var test = new CompilationTest(
            "using System.Linq;\n"
                + Header
                + "\n"
                + QueryTypes
                + $$"""

                [Step] public sealed partial record AddKey
                {
                    private IStep<int> Execute() => Create().Map(_ => {{TypedFrom}});
                    private static IStep<int> Create() => Step(() => 1);
                }
                """,
            withImplementationOutput: true);

        // act
        var run = RunWithCompanion(test, QueryCompanion);
        var issues = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM201", issue.Id);
        Assert.Equal(DiagnosticSeverity.Error, issue.Severity);
        Assert.Equal(
            QuerySource,
            run.Input.SyntaxTrees.Single()
                .GetText(TestContext.Current.CancellationToken)
                .ToString(issue.Location.SourceSpan));
        Assert.Single(run.Output.GetTypeByMetadataName("Shop.Steps")!.GetMembers("AddKey"));
    }

    [Theory]
    [InlineData("Step", true, false)]
    [InlineData("Step", false, false)]
    [InlineData("Steps.Step", true, false)]
    [InlineData("Steps.Step", false, false)]
    [InlineData("Step", true, true)]
    public async Task Run_Should_UseTheApplicationFactory_When_ARecordIsNamedStep(
        string factory,
        bool import,
        bool takesLambda)
    {
        // arrange
        var header = import ? Header : Header.Replace("using static Foam.Flow;", "", StringComparison.Ordinal);
        var parameter = takesLambda ? "Func<int> Value" : "string Value";
        var value = takesLambda ? "Value()" : "Value.Length";
        var argument = takesLambda ? "() => 2" : "\"ab\"";
        var test = new CompilationTest(
            header
                + "\n"
                + $$"""
                [Step] public sealed partial record Step({{parameter}}) { private int Execute() => {{value}}; }
                [Step] public sealed partial record AddKey
                {
                    private IStep<int> Execute() => from n in Load(1) from size in {{factory}}({{argument}}) select n + size;
                    public static async Task<int[]> Probe()
                    {
                        var step = new AddKey();
                        var runtime = StepRuntime.Default;
                        return [(await runtime.RunAsync(Plan, step, default)).Value,
                            (await runtime.RunAsync(Plan.RewriteWithoutCompiledMethods(), step, default)).Value];
                    }
                }
                """,
            withImplementationOutput: true);

        // act
        var values = await Invoke<int[]>(test.Run(allowAuthoredErrors: true));

        // assert
        Assert.Equal([3, 3], values);
    }

    [Theory]
    [InlineData("Step(() => 1)", "", "FOAM231")]
    [InlineData("Create()", "public IStep<int> Create() => Step(() => 1);", "FOAM231")]
    [InlineData("Create(1)", "private IStep<T> Create<T>(T value) => Step(() => value);", "FOAM231")]
    [InlineData("Create()", "private IStep<int> Create() => Step(Result<int> () => Error(5));", "FOAM311")]
    [InlineData(
        "Create()",
        "private IStep<int> Create() => Step(() => Id > 0 ? Error(Gen.Make()) : Ok(1));",
        "FOAM505")]
    public async Task Generate_Should_KeepTheFactory_When_ThePrivateStepDeclarationIsRejected(
        string body,
        string member,
        string expected)
    {
        // arrange
        var test = Create(
            $$"""
            [Step] public sealed partial record AddKey(int Id)
            {
                private IStep<int> Execute() => {{body}};
                {{member}}
            }
            [Step] public sealed partial record Caller { private IStep<int> Execute() => AddKey(1); }
            [Step] public sealed partial record OtherCaller { private IStep<int> Execute() => AddKey(2).Then(Caller()); }
            """);
        const string companion = "namespace Shop; public static class Gen { public static Missing Make() => new(1); }";

        // act
        var run = RunWithCompanion(test, companion);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Equal(expected, Assert.Single(diagnostics).Id);
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Single(run.Output.GetTypeByMetadataName("Shop.Steps")!.GetMembers("AddKey"));
    }

    [Theory]
    [InlineData("Gen.Value()")]
    [InlineData("{ var value = Gen.Value(); return value; }")]
    public async Task Run_Should_UseTheFactory_When_AnUnboundLambdaBelongsToAnApplicationStep(string body)
    {
        // arrange
        var test = Create(
            $$"""
            [Step] public sealed partial record Step(Func<int, int, int, int, int, int, int, int, int, int> Body)
            {
                private int Execute() => Body(1, 2, 3, 4, 5, 6, 7, 8, 9);
            }
            [Step] public sealed partial record AddKey
            {
                private IStep<int> Execute()
                    => Step((int a, int b, int c, int d, int e, int f, int g, int h, int i) => {{body}});
                public static async Task<int[]> Probe()
                {
                    var runtime = StepRuntime.Default;
                    var step = new AddKey();
                    return [(await runtime.RunAsync(Plan, step, default)).Value,
                        (await runtime.RunAsync(Plan.RewriteWithoutCompiledMethods(), step, default)).Value];
                }
            }
            """);
        const string companion = "namespace Shop; public static class Gen { public static int Value() => 7; }";

        // act
        var values = await Invoke<int[]>(RunWithCompanion(test, companion));

        // assert
        Assert.Equal([7, 7], values);
    }

    [Theory]
    [InlineData("private", "store => store.Base")]
    [InlineData("public", "() => Gen.Value()")]
    public async Task Generate_Should_RejectOnlyTheDeclaration_When_AnUnboundCallCanOnlyBeFlowStep(
        string visibility,
        string lambda)
    {
        // arrange
        var test = Create(
            $$"""
            [Step] public sealed partial record AddKey
            {
                private IStep<int> Execute() => Read();
                {{visibility}} IStep<int> Read() => Step({{lambda}});
            }
            [Step] public sealed partial record Caller { private IStep<int> Execute() => AddKey(); }
            """);
        const string companion = "namespace Shop; public static class Gen { public static int Value() => 7; }";

        // act
        var run = RunWithCompanion(test, companion);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Equal("FOAM231", Assert.Single(diagnostics).Id);
        Assert.Equal("FOAM231", Assert.Single(run.GeneratorDiagnostics).Id);
        Assert.Single(run.Output.GetTypeByMetadataName("Shop.Steps")!.GetMembers("AddKey"));
    }

    [Theory]
    [InlineData("Read()", "public IStep<int> Read() => Step(Result<int> () => Error(new Missing(1)));", "FOAM231")]
    [InlineData("Read()", "private IStep<int> Read() => Step(Result<int> () => Error(Gen.Error()));", "FOAM505")]
    [InlineData("Read().Map(_ => " + TypedFrom + ")", "private IStep<int> Read() => Step(() => 1);", "FOAM201")]
    public async Task Generate_Should_NotWarnAboutRecovery_When_TheCalleePlanWasRejected(
        string body,
        string member,
        string expected)
    {
        // arrange
        var test = new CompilationTest(
            "using System.Linq;\nusing Foam.Resilience;\n"
                + Header
                + "\n"
                + QueryTypes
                + $$"""

                [Step] public sealed partial record AddKey
                {
                    private IStep<int> Execute() => {{body}};
                    {{member}}
                }
                [Step] public sealed partial record Recover { private IStep<int> Execute() => AddKey().OrElse(_ => Ok(1)); }
                [Step] public sealed partial record Map { private IStep<int> Execute() => AddKey().MapError(_ => new Denied(1)); }
                [Step] public sealed partial record Retry { private IStep<int> Execute() => AddKey().Retry(Schedule.On<Missing>(Schedule.Recurs(1))); }
                """,
            withResilience: true,
            withImplementationOutput: true);
        var companion = QueryCompanion + "\npublic static class Gen { public static Missing Error() => new(7); }";

        // act
        var issues = await RunWithCompanion(test, companion).AnalyzeAsync();

        // assert
        Assert.Equal(expected, Assert.Single(issues).Id);
    }

    private static RunResult RunWithCompanion(CompilationTest test, string companion)
    {
        var input = test.Compilation;
        var token = TestContext.Current.CancellationToken;
        var options = (CSharpParseOptions)input.SyntaxTrees.Single().Options;
        var driver = CSharpGeneratorDriver.Create(
            [new FoamGenerator().AsSourceGenerator(), new CompanionGenerator(companion).AsSourceGenerator()],
            parseOptions: options);
        var run = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics, token);
        return new(input, (CSharpCompilation)output, run.GetRunResult().Results[0], diagnostics);
    }

    private static CompilationTest Create(string source) => new(Header + "\n" + source, withImplementationOutput: true);

    private sealed class CompanionGenerator(string source) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
            => context.RegisterSourceOutput(
                context.CompilationProvider,
                (output, _) => output.AddSource("Companion.g.cs", source));
    }
}
