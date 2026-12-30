using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class LeafOutcomeDroppedResultTests
{
    public static MatrixTheoryData<
        (string Return, string Value, string Body, string? Outcome, string? Repair),
        bool
    > Rows
        => new(
            [
                (
                    "Task",
                    "Unit",
                    "=> Task.FromResult(Bad ? Error(new Denied()) : Ok());",
                    "Error(new Denied())",
                    "Task<Result<Unit>>"),
                ("Task", "Unit", "=> SaveAsync();", "SaveAsync()", "Task<Result<Unit>>"),
                (
                    "async ValueTask",
                    "Unit",
                    "=> await ValueTask.FromResult(Bad ? Error(new Denied()) : Ok());",
                    "Error(new Denied())",
                    "ValueTask<Result<Unit>>"),
                (
                    "async ValueTask",
                    "Unit",
                    "=> await SaveValueAsync();",
                    "await SaveValueAsync()",
                    "ValueTask<Result<Unit>>"),
                ("void", "Unit", "=> Error(new Denied());", "Error(new Denied())", "Result<Unit>"),
                ("void", "Unit", "=> Write();", "Write()", "Result<Unit>"),
                ("object", "object", "=> Bad ? Error(new Denied()) : 1;", "Error(new Denied())", "Result<object>"),
                (
                    "Task<object>",
                    "object",
                    "=> Task.FromResult<object>(Bad ? Error(new Denied()) : 1);",
                    "Error(new Denied())",
                    "Task<Result<object>>"),
                (
                    "object",
                    "object",
                    "=> Bad switch { true => Error(new Denied()), _ => 1 };",
                    "Error(new Denied())",
                    "Result<object>"),
                ("object", "object", "=> Write();", "Write()", "Result<object>"),
                ("object", "object", "{ Result<Unit> result = Write(); return result; }", "result", "Result<object>"),
                ("object", "object", "=> (object)Error(new Denied());", "Error(new Denied())", "Result<object>"),
                (
                    "object",
                    "object",
                    "=> (object?)null ?? Error(new Denied());",
                    "Error(new Denied())",
                    "Result<object>"),
                (
                    "object",
                    "object",
                    "{ Result<Unit>? result = Write(); return result ?? default; }",
                    "result ?? default",
                    "Result<object>"),
                ("Task", "Unit", "=> store.SaveAsync();", null, null),
                ("ValueTask", "Unit", "=> ValueTask.CompletedTask;", null, null),
                ("async Task", "Unit", "{ await store.SaveAsync(); await SaveAsync(); }", null, null),
                (
                    "async ValueTask",
                    "Unit",
                    "{ await store.SaveAsync(); await store.SaveAsync(); await SaveAsync(); Write(); }",
                    null,
                    null),
                ("void", "Unit", "=> store.Touch();", null, null),
                ("void", "Unit", "=> _ = Write();", null, null),
                ("object", "object", "=> Bad ? 1 : 2;", null, null),
                ("Task<object>", "object", "=> Task.FromResult<object>(Bad ? 1 : 2);", null, null),
                ("object", "object", "=> Handle(Error(new Denied()));", null, null),
                ("object", "object", "=> Write() switch { { IsOk: true } => 1, _ => 2 };", null, null),
                ("object", "object", "=> Hide(Write());", null, null),
                ("Failure", "Failure", "=> Error(new Denied());", null, null),
                ("void", "Unit", "=> store.Last = Write();", null, null),
                ("async Task", "Unit", "=> store.Last = await SaveAsync();", null, null),
                ("async ValueTask", "Unit", "=> store.Last = await SaveAsync();", null, null),
                ("void", "Unit", "=> store.Maybe ??= Write();", null, null),
                ("object", "object", "=> store.Last = Write();", "store.Last = Write()", "Result<object>"),
                ("Reply", "Reply", "=> Write();", null, null),
                ("Reply", "Reply", "=> (Reply)Write();", null, null),
                ("async Task<Reply>", "Reply", "=> await SaveAsync();", null, null),
                ("Task<Reply>", "Reply", "=> Task.FromResult<Reply>(Write());", null, null),
                ("object", "object", "=> Task.FromResult<Reply>(Write());", null, null),
                ("Answer", "Answer", "=> Write();", null, null),
                ("object", "object", "=> Bad ? Write() : new Answer(\"x\");", null, null),
                ("async Task<object>", "object", "=> await Task.FromResult<Answer>(Write());", null, null),
                ("Result<Unit>?", "Result<Unit>?", "=> Write();", null, null),
                ("Result<Unit>[]", "Result<Unit>[]", "=> new[] { Write() };", null, null),
                ("(Result<Unit>, int)", "(Result<Unit>, int)", "=> (Write(), 1);", null, null),
                (
                    "Task<object>",
                    "object",
                    "=> Task.FromResult<object>(Bad ? Error(new Denied()) : Ok());",
                    "Error(new Denied())",
                    "Task<Result<object>>"),
                (
                    "async Task",
                    "Unit",
                    "=> await new StepExecutor().ExecuteAsync(new Load(1));",
                    "await new StepExecutor().ExecuteAsync(new Load(1))",
                    "Task<Result<Unit>>"),
                ("void", "Unit", "=> MaybeStore?.Write();", "MaybeStore?.Write()", "Result<Unit>"),
                ("object?", "object?", "=> MaybeStore?.Write();", "MaybeStore?.Write()", "Result<object?>"),
                ("ValueTask", "Unit", "=> new ValueTask(SaveAsync());", "SaveAsync()", "ValueTask<Result<Unit>>"),
                ("ValueTask", "Unit", "=> new(SaveAsync());", "SaveAsync()", "ValueTask<Result<Unit>>"),
                (
                    "Task",
                    "Unit",
                    "=> Task.WhenAll(SaveAsync(), SaveAsync());",
                    "Task.WhenAll(SaveAsync(), SaveAsync())",
                    "Task<Result<Unit>>"),
                (
                    "async Task",
                    "Unit",
                    "=> await Task.WhenAll(SaveAsync(), SaveAsync());",
                    "await Task.WhenAll(SaveAsync(), SaveAsync())",
                    "Task<Result<Unit>>"),
                (
                    "async Task",
                    "Unit",
                    "=> await Task.WhenAll(SaveAsync(), SaveAsync()).ConfigureAwait(false);",
                    "await Task.WhenAll(SaveAsync(), SaveAsync()).ConfigureAwait(false)",
                    "Task<Result<Unit>>"),
                (
                    "Task",
                    "Unit",
                    "=> Task.WhenAll(SaveAsync(), SaveAsync()).WaitAsync(TimeSpan.FromSeconds(5));",
                    "Task.WhenAll(SaveAsync(), SaveAsync()).WaitAsync(TimeSpan.FromSeconds(5))",
                    "Task<Result<Unit>>"),
                ("Task", "Unit", "=> Task.WhenAll(store.SaveAsync(), store.SaveAsync());", null, null),
                ("Task<Result<Unit>[]>", "Result<Unit>[]", "=> Task.WhenAll(SaveAsync(), SaveAsync());", null, null),
                ("ValueTask", "Unit", "=> new(store.SaveAsync());", null, null)
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(Rows))]
    public async Task Analyze_Should_ReportOnlyDroppedOutcomes_When_TheStepDoesNotReturnAResult(
        (string Return, string Value, string Body, string? Outcome, string? Repair) row,
        bool privateStep)
    {
        // arrange
        var (returns, value, body, outcome, repair) = row;
        var code = privateStep
            ? $"private IStep<{value}> Execute() => Save(); private IStep<{value}> Save() => Step({returns} (Store store) => {LambdaBody(body)});"
            : $"private {returns} Execute(Store store) {body}";
        var test = new CompilationTest(Source(code));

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
            Assert.Contains(
                $"'App.SaveRecord.{(privateStep ? "Save" : "Execute")}' drops '{outcome}'",
                issue.GetMessage());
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
    [InlineData("Step<Store>((Store store) => SaveAsync())", "and remove the type arguments from 'Step'")]
    [InlineData("Step<object>(() => Write())", "and remove the type arguments from 'Step'", "object", "Result<object>")]
    [InlineData("Step(() => SaveAsync())", null, "Unit", "returns an unclear outcome")]
    [InlineData("Step<Result<Unit>>(() => Write())", null, "Result<Unit>", null)]
    public async Task Analyze_Should_ExplainTheSelectedOverload_When_AStepHasOrOmitsTypeArguments(
        string call,
        string? advice,
        string value = "Unit",
        string? repair = "Task<Result<Unit>>")
    {
        // arrange
        var test = new CompilationTest(
            Source($"private IStep<{value}> Execute() => Save(); private IStep<{value}> Save() => {call};"));

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        if (repair is null)
        {
            Assert.Empty(issues);
        }
        else
        {
            var issue = Assert.Single(issues);
            Assert.Equal("FOAM301", issue.Id);
            if (advice is not null)
            {
                Assert.Contains($"'{repair}'", issue.GetMessage());
                Assert.Contains(advice, issue.GetMessage());
            }
            else
            {
                Assert.Contains(repair, issue.GetMessage());
            }
        }
    }

    [Theory]
    [InlineData("Result<Result<Unit>>", "Result<Unit>", "Ok<Result<Unit>>(Write())", false)]
    [InlineData("Result<Result<Unit>>", "Result<Unit>", "Ok<Result<Unit>>(Write())", true)]
    [InlineData("object", "object", "Ok(Write())", false)]
    [InlineData("object", "object", "Ok(Write())", true)]
    [InlineData("object", "object", "Ok(Note())", false)]
    [InlineData("object", "object", "Ok(Note())", true)]
    public async Task Analyze_Should_KeepOnlyTheDataDiagnostic_When_OkWrapsAComputation(
        string returns,
        string value,
        string expression,
        bool privateStep)
    {
        // arrange
        var code = privateStep
            ? $"private IStep<{value}> Execute() => Save(); private IStep<{value}> Save() => Step({returns} () => {expression});"
            : $"private {returns} Execute() => {expression};";
        var run = new CompilationTest(Source(code)).Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal("FOAM205", Assert.Single(issues).Id);
    }

    [Theory]
    [InlineData("Task<Result<Unit>>", "Unit", "=> Task.FromResult(Bad ? Error(new Denied()) : Ok());")]
    [InlineData("ValueTask<Result<Unit>>", "Unit", "=> ValueTask.FromResult(Bad ? Error(new Denied()) : Ok());")]
    [InlineData("Result<Unit>", "Unit", "=> Error(new Denied());")]
    [InlineData("Result<object>", "object", "=> Bad ? Error(new Denied()) : Ok<object>(1);")]
    [InlineData("Task<Result<object>>", "object", "=> Task.FromResult(Bad ? Error(new Denied()) : Ok<object>(1));")]
    [InlineData(
        "Result<Unit>",
        "Unit",
        "{ var result = Write(); return result.IsOk ? Ok() : result.Error.Value switch { Denied error => Error(error), _ => throw new System.InvalidOperationException() }; }")]
    public async Task Analyze_Should_AcceptTheWrittenReturnType_When_EachOutcomeIsExplicit(
        string returns,
        string value,
        string body)
    {
        // arrange
        var leaf = new CompilationTest(Source($"private {returns} Execute(Store store) {body}"));
        var privateStep = new CompilationTest(
            Source(
                $"private IStep<{value}> Execute() => Save(); private IStep<{value}> Save() => Step({returns} (Store store) => {LambdaBody(body)});"));

        // act
        var leafRun = leaf.Run();
        var privateRun = privateStep.Run();

        // assert
        leafRun.AssertValid();
        privateRun.AssertValid();
        Assert.Empty(await leafRun.AnalyzeAsync());
        Assert.Empty(await privateRun.AnalyzeAsync());
    }

    private static string LambdaBody(string body)
        => body.StartsWith("=> ", StringComparison.Ordinal) ? body[3..^1] : body;

    private static string Source(string execute)
        => $$"""
            using System;
            using System.Threading.Tasks;
            using Foam;
            using static App.Steps;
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

            [Step] public sealed partial record Note
            {
                private int Execute() => 1;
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
