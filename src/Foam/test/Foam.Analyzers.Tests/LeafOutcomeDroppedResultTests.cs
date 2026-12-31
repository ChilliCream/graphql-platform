using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class LeafOutcomeDroppedResultTests
{
    public static TheoryData<(string Return, string Body, string? Outcome, string? Repair)> Rows
        => [
            (
                "Task",
                "=> Task.FromResult(Bad ? Error(new Denied()) : Ok());",
                "Error(new Denied())",
                "Task<Result<Unit>>"),
            ("Task", "=> SaveAsync();", "SaveAsync()", "Task<Result<Unit>>"),
            (
                "async ValueTask",
                "=> await ValueTask.FromResult(Bad ? Error(new Denied()) : Ok());",
                "Error(new Denied())",
                "ValueTask<Result<Unit>>"),
            ("async ValueTask", "=> await SaveValueAsync();", "await SaveValueAsync()", "ValueTask<Result<Unit>>"),
            ("void", "=> Error(new Denied());", "Error(new Denied())", "Result<Unit>"),
            ("void", "=> Write();", "Write()", "Result<Unit>"),
            ("object", "=> Bad ? Error(new Denied()) : 1;", "Error(new Denied())", "Result<object>"),
            (
                "Task<object>",
                "=> Task.FromResult<object>(Bad ? Error(new Denied()) : 1);",
                "Error(new Denied())",
                "Task<Result<object>>"),
            (
                "object",
                "=> Bad switch { true => Error(new Denied()), _ => 1 };",
                "Error(new Denied())",
                "Result<object>"),
            ("object", "=> Write();", "Write()", "Result<object>"),
            ("object", "{ Result<Unit> result = Write(); return result; }", "result", "Result<object>"),
            ("object", "=> (object)Error(new Denied());", "Error(new Denied())", "Result<object>"),
            ("object", "=> (object?)null ?? Error(new Denied());", "Error(new Denied())", "Result<object>"),
            (
                "object",
                "{ Result<Unit>? result = Write(); return result ?? default; }",
                "result ?? default",
                "Result<object>"),
            ("Task", "=> store.SaveAsync();", null, null),
            ("ValueTask", "=> ValueTask.CompletedTask;", null, null),
            ("async Task", "{ await store.SaveAsync(); await SaveAsync(); }", null, null),
            (
                "async ValueTask",
                "{ await store.SaveAsync(); await store.SaveAsync(); await SaveAsync(); Write(); }",
                null,
                null),
            ("void", "=> store.Touch();", null, null),
            ("void", "=> _ = Write();", null, null),
            ("object", "=> Bad ? 1 : 2;", null, null),
            ("Task<object>", "=> Task.FromResult<object>(Bad ? 1 : 2);", null, null),
            ("object", "=> Handle(Error(new Denied()));", null, null),
            ("object", "=> Write() switch { { IsOk: true } => 1, _ => 2 };", null, null),
            ("object", "=> Hide(Write());", null, null),
            ("Failure", "=> Error(new Denied());", null, null),
            ("void", "=> store.Last = Write();", null, null),
            ("async Task", "=> store.Last = await SaveAsync();", null, null),
            ("async ValueTask", "=> store.Last = await SaveAsync();", null, null),
            ("void", "=> store.Maybe ??= Write();", null, null),
            ("object", "=> store.Last = Write();", "store.Last = Write()", "Result<object>"),
            ("Reply", "=> Write();", null, null),
            ("Reply", "=> (Reply)Write();", null, null),
            ("async Task<Reply>", "=> await SaveAsync();", null, null),
            ("Task<Reply>", "=> Task.FromResult<Reply>(Write());", null, null),
            ("object", "=> Task.FromResult<Reply>(Write());", null, null),
            ("Answer", "=> Write();", null, null),
            ("object", "=> Bad ? Write() : new Answer(\"x\");", null, null),
            ("async Task<object>", "=> await Task.FromResult<Answer>(Write());", null, null),
            ("Result<Unit>?", "=> Write();", null, null),
            ("Result<Unit>[]", "=> new[] { Write() };", null, null),
            ("(Result<Unit>, int)", "=> (Write(), 1);", null, null),
            (
                "Task<object>",
                "=> Task.FromResult<object>(Bad ? Error(new Denied()) : Ok());",
                "Error(new Denied())",
                "Task<Result<object>>"),
            (
                "async Task",
                "=> await new StepExecutor().ExecuteAsync(new Load(1));",
                "await new StepExecutor().ExecuteAsync(new Load(1))",
                "Task<Result<Unit>>"),
            ("void", "=> MaybeStore?.Write();", "MaybeStore?.Write()", "Result<Unit>"),
            ("object?", "=> MaybeStore?.Write();", "MaybeStore?.Write()", "Result<object?>"),
            ("ValueTask", "=> new ValueTask(SaveAsync());", "SaveAsync()", "ValueTask<Result<Unit>>"),
            ("ValueTask", "=> new(SaveAsync());", "SaveAsync()", "ValueTask<Result<Unit>>"),
            (
                "Task",
                "=> Task.WhenAll(SaveAsync(), SaveAsync());",
                "Task.WhenAll(SaveAsync(), SaveAsync())",
                "Task<Result<Unit>>"),
            (
                "async Task",
                "=> await Task.WhenAll(SaveAsync(), SaveAsync());",
                "await Task.WhenAll(SaveAsync(), SaveAsync())",
                "Task<Result<Unit>>"),
            (
                "async Task",
                "=> await Task.WhenAll(SaveAsync(), SaveAsync()).ConfigureAwait(false);",
                "await Task.WhenAll(SaveAsync(), SaveAsync()).ConfigureAwait(false)",
                "Task<Result<Unit>>"),
            (
                "Task",
                "=> Task.WhenAll(SaveAsync(), SaveAsync()).WaitAsync(TimeSpan.FromSeconds(5));",
                "Task.WhenAll(SaveAsync(), SaveAsync()).WaitAsync(TimeSpan.FromSeconds(5))",
                "Task<Result<Unit>>"),
            ("Task", "=> Task.WhenAll(store.SaveAsync(), store.SaveAsync());", null, null),
            ("Task<Result<Unit>[]>", "=> Task.WhenAll(SaveAsync(), SaveAsync());", null, null),
            ("ValueTask", "=> new(store.SaveAsync());", null, null)
        ];

    [Theory]
    [MemberData(nameof(Rows))]
    public async Task Analyze_Should_ReportOnlyDroppedOutcomes_When_TheStepDoesNotReturnAResult(
        (string Return, string Body, string? Outcome, string? Repair) row)
    {
        // arrange
        var (returns, body, outcome, repair) = row;
        var test = new CompilationTest(Source($"private {returns} Execute(Store store) {body}"));

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        if (outcome is null)
        {
            Assert.Empty(diagnostics);
        }
        else
        {
            var issue = Assert.Single(diagnostics);
            Assert.Equal("FOAM301", issue.Id);
            Assert.Equal(DiagnosticSeverity.Error, issue.Severity);
            Assert.Equal(
                outcome,
                issue
                    .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                    .ToString(issue.Location.SourceSpan));
            Assert.Contains($"'App.SaveRecord.Execute' drops '{outcome}'", issue.GetMessage());
            Assert.Contains($"'{repair}'", issue.GetMessage());
            if (returns == "void")
            {
                Assert.Contains("_ =", issue.GetMessage());
                Assert.Contains("Return 'Ok()'", issue.GetMessage());
                Assert.Contains("'Error(error)'", issue.GetMessage());
            }
        }
    }

    [Theory]
    [InlineData("Result<Result<Unit>>", "Ok<Result<Unit>>(Write())")]
    [InlineData("object", "Ok(Write())")]
    [InlineData("object", "Ok(Note())")]
    public async Task Analyze_Should_KeepOnlyTheDataDiagnostic_When_OkWrapsAComputation(
        string returns,
        string expression)
    {
        // arrange
        var test = new CompilationTest(Source($"private {returns} Execute() => {expression};"));

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal("FOAM205", Assert.Single(issues).Id);
    }

    [Theory]
    [InlineData("Task<Result<Unit>>", "=> Task.FromResult(Bad ? Error(new Denied()) : Ok());")]
    [InlineData("ValueTask<Result<Unit>>", "=> ValueTask.FromResult(Bad ? Error(new Denied()) : Ok());")]
    [InlineData("Result<Unit>", "=> Error(new Denied());")]
    [InlineData("Result<object>", "=> Bad ? Error(new Denied()) : Ok<object>(1);")]
    [InlineData("Task<Result<object>>", "=> Task.FromResult(Bad ? Error(new Denied()) : Ok<object>(1));")]
    [InlineData(
        "Result<Unit>",
        "{ var result = Write(); return result.IsOk ? Ok() : result.Error.Value switch { Denied error => Error(error), _ => throw new System.InvalidOperationException() }; }")]
    public async Task Analyze_Should_AcceptTheWrittenReturnType_When_EachOutcomeIsExplicit(string returns, string body)
    {
        // arrange
        var test = new CompilationTest(Source($"private {returns} Execute(Store store) {body}"));

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
    }

    private static string Source(string execute)
        => $$"""
            using System;
            using System.Threading.Tasks;
            using Foam;
            using static App.SExtensions;
            using static Foam.Flow;

            namespace App;

            public sealed record Denied;
            public sealed record Reply(bool Succeeded)
            {
                public static implicit operator Reply(Result<Unit> result) => new(result.IsOk);
            }
            public union Answer(Result<Unit>, string);

            [Step] public sealed partial record Load(int Id)
            {
                private Result<int> Execute() => Id == 0 ? Ok(Id) : Error(new Denied());
            }

            public static partial class S
            {
                [Step] public sealed partial record Note
                {
                    private int Execute() => 1;
                }
            }

            public sealed class Store
            {
                public Result<Unit> Last { get; set; }
                public Result<Unit>? Maybe { get; set; }
                public Result<Unit> Write() => Ok();
                public Task SaveAsync() => Task.CompletedTask;
                public void Touch() { }
            }

            [Step]
            public sealed partial record SaveRecord(bool Bad)
            {
                {{execute}}

                private Store? MaybeStore => Bad ? new Store() : null;
                private Result<Unit> Write() => Bad ? Error(new Denied()) : Ok();
                private Task<Result<Unit>> SaveAsync() => Task.FromResult(Write());
                private ValueTask<Result<Unit>> SaveValueAsync() => ValueTask.FromResult(Write());
                private static int Handle(Failure _) => 1;
                private static object Hide<T>(T value) => value!;
            }
            """;
}
