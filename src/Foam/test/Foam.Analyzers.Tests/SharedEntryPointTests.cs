namespace Foam.Analyzers.Tests;

public class SharedEntryPointTests
{
    [Theory]
    [InlineData("Steps.Load().RunAsync(default).IsCompleted", "Steps.Load().RunAsync", "RunAsync")]
    [InlineData(
        "StepRuntime.Default.RunAsync(Load.Plan, Steps.Load(), default).IsCompleted",
        "StepRuntime.Default.RunAsync",
        "RunAsync")]
    public async Task Analyze_Should_RejectDirectExecution_When_ACompositionCallsTheSharedEntryPoint(
        string call,
        string location,
        string method)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;

            [Step]
            public readonly partial record struct Load
            {
                private Result<int> Execute() => Flow.Ok(7);
            }

            [Step]
            public partial record Read
            {
                private IStep<bool> Execute() => Flow.Ok({{call}});
            }
            """);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var diagnostic = Assert.Single(issues);
        var expression = diagnostic
            .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(diagnostic.Location.SourceSpan);
        Assert.Equal(("FOAM207", location), (diagnostic.Id, expression));
        Assert.Contains($"{location}(", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.Contains($".{method}(", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    private const string ExecutorModel = """
        #nullable enable
        using System.Threading;
        using System.Threading.Tasks;
        using Foam;

        public sealed class Decorator(IStepExecutor inner) : IStepExecutor
        {
            public ValueTask<Result<T>> ExecuteAsync<T>(IStep<T> step, CancellationToken cancellationToken = default)
                => inner.ExecuteAsync<T>(step, cancellationToken);

            public ValueTask<TResult> ExecuteAsync<T, TResult>(
                ITypedStep<T, TResult> step,
                CancellationToken cancellationToken = default)
                where TResult : IStepResult<TResult, T>
                => inner.ExecuteAsync(step, cancellationToken);
        }

        [Step]
        public readonly partial record struct Load(int Id)
        {
            private Result<int> Execute() => Flow.Ok(Id);
        }
        """;

    public static TheoryData<string, string, string> ExecutorCalls
        => new()
        {
            {
                "Executor.ExecuteAsync((IStep<int>)Steps.Load(1)).IsCompleted",
                "Executor.ExecuteAsync",
                "IStepExecutor.ExecuteAsync<int>("
            },
            {
                "Executor.ExecuteAsync(Steps.Load(1)).IsCompleted",
                "Executor.ExecuteAsync",
                "IStepExecutor.ExecuteAsync<int, Load.Result>("
            },
            {
                "Concrete.ExecuteAsync((IStep<int>)Steps.Load(1)).IsCompleted",
                "Concrete.ExecuteAsync",
                "StepExecutor.ExecuteAsync<int>("
            },
            {
                "Concrete.ExecuteAsync(Steps.Load(1)).IsCompleted",
                "Concrete.ExecuteAsync",
                "StepExecutor.ExecuteAsync<int, Load.Result>("
            },
            {
                "Optional?.ExecuteAsync(Steps.Load(1)).IsCompleted ?? false",
                ".ExecuteAsync",
                "StepExecutor.ExecuteAsync<int, Load.Result>("
            },
            {
                "Custom.ExecuteAsync(Steps.Load(1)).IsCompleted",
                "Custom.ExecuteAsync",
                "Decorator.ExecuteAsync<int, Load.Result>("
            },
            {
                "Runtime.ExecuteAsync(Steps.Load(1), default).IsCompleted",
                "Runtime.ExecuteAsync",
                "StepRuntime.ExecuteAsync<int>("
            },
            {
                "Runtime.ExecuteAsync(Load.Plan, Steps.Load(1), default).IsCompleted",
                "Runtime.ExecuteAsync",
                "StepRuntime.ExecuteAsync<Load, int>("
            }
        };

    [Theory]
    [MemberData(nameof(ExecutorCalls))]
    public async Task Analyze_Should_RejectDirectExecution_When_ACompositionCallsAnExecutor(
        string call,
        string location,
        string method)
    {
        // arrange
        var test = new CompilationTest(ExecutorModel);
        test.Add(
            $$"""
            #nullable enable
            using Foam;

            [Step]
            public partial record InBody(
                IStepExecutor Executor,
                StepExecutor Concrete,
                StepExecutor? Optional,
                Decorator Custom,
                StepRuntime Runtime)
            {
                private IStep<bool> Execute() => Flow.Ok({{call}});
            }

            [Step]
            public partial record InChain(
                IStepExecutor Executor,
                StepExecutor Concrete,
                StepExecutor? Optional,
                Decorator Custom,
                StepRuntime Runtime)
            {
                private IStep<bool> Execute() => Steps.Load(2).Map(value => {{call}});
            }
            """,
            "Compositions.cs");

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal(
            [("FOAM207", location), ("FOAM207", location)],
            issues.Select(issue =>
                (
                    issue.Id,
                    issue
                        .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                        .ToString(issue.Location.SourceSpan))
            ));
        Assert.All(issues, issue => Assert.Contains(method, issue.GetMessage(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Analyze_Should_AllowExecuteAsync_When_TheMethodDoesNotImplementTheExecutor()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;

            public sealed class Command : IStepExecutor
            {
                public System.Threading.Tasks.ValueTask<Result<T>> ExecuteAsync<T>(
                    IStep<T> step,
                    System.Threading.CancellationToken cancellationToken = default) => default;

                public System.Threading.Tasks.ValueTask<TResult> ExecuteAsync<T, TResult>(
                    ITypedStep<T, TResult> step,
                    System.Threading.CancellationToken cancellationToken = default)
                    where TResult : IStepResult<TResult, T> => default;

                public bool ExecuteAsync(int id) => id > 0;
            }

            [Step]
            public partial record Read(Command Command)
            {
                private IStep<bool> Execute() => Flow.Ok(Command.ExecuteAsync(1));
            }
            """);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
    }

    [Fact]
    public async Task Analyze_Should_AllowExecutorCalls_When_TheyAreOutsideAComposition()
    {
        // arrange
        var calls = string.Join(",\n", ExecutorCalls.Select(static row => row.Data.Item1));
        var test = new CompilationTest(ExecutorModel);
        test.Add(
            $$"""
            #nullable enable
            using Foam;

            public static class Caller
            {
                public static bool[] Call(
                    IStepExecutor Executor,
                    StepExecutor Concrete,
                    StepExecutor? Optional,
                    Decorator Custom,
                    StepRuntime Runtime) =>
                [
                    {{calls}}
                ];
            }

            [Step]
            public partial record InLeaf(
                IStepExecutor Executor,
                StepExecutor Concrete,
                StepExecutor? Optional,
                Decorator Custom,
                StepRuntime Runtime)
            {
                private Result<bool[]> Execute() => Flow.Ok<bool[]>(
                [
                    {{calls}}
                ]);
            }
            """,
            "Callers.cs");

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
    }
}
