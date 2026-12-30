using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class PrivateStepReturnTests
{
    private const string Imports = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;
        using static Shop.Steps;
        namespace Shop;
        public ref struct Buffer;
        [Step] public sealed partial record Number { private int Execute() => 1; }
        """;

    [Theory]
    [InlineData("Task<Task>", "Task", "Task.FromResult(Task.CompletedTask)", "one task")]
    [InlineData("Task<Task<int>>", "Task<int>", "Task.FromResult(Task.FromResult(1))", "one task", "")]
    [InlineData(
        "ValueTask<ValueTask<int>>",
        "ValueTask<int>",
        "new ValueTask<ValueTask<int>>(new ValueTask<int>(1))",
        "one task",
        "")]
    [InlineData("ValueTask<ValueTask<int>>", "ValueTask<int>", "default", "one task")]
    [InlineData("Task<ValueTask>", "ValueTask", "default!", "one task")]
    [InlineData("dynamic", "object", "1", "dynamic")]
    [InlineData("dynamic", "dynamic", "1", "dynamic", "object")]
    [InlineData("Result<dynamic>", "object", "Ok<dynamic>(1)", "dynamic")]
    [InlineData("ValueTask<(dynamic, int)?>", "(object, int)?", "default", "dynamic")]
    [InlineData("List<dynamic>", "List<dynamic>", "[]", "dynamic")]
    [InlineData("Span<int>", "Span<int>", "default", "non-ref-like")]
    [InlineData("Buffer", "Buffer", "default", "non-ref-like")]
    [InlineData("ref int", "int", "throw new InvalidOperationException()", "by value")]
    [InlineData("Task<Number>", "Number", "default!", "compose")]
    public async Task Generate_Should_ReportOneReturnError_When_TheSameOutcomeIsInvalidInEitherForm(
        string returned,
        string value,
        string body,
        string advice,
        string? callback = null)
    {
        // arrange
        var leaf = new CompilationTest(
            Imports
                + "\n"
                + $$"""
                [Step] public sealed partial record Plain { private {{returned}} Execute() => {{body}}; }
                """,
            reference: MetadataReference.CreateFromFile(
                typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location));
        var composed = new CompilationTest(
            Imports
                + "\n"
                + $$"""
                [Step] public sealed partial record AddKey
                {
                    private IStep<int> Execute() => Save().Map(_ => 1);
                    private IStep<{{value}}> Save() => Step({{callback ?? returned}} () => {{body}});
                }
                [Step] public sealed partial record Caller { private IStep<int> Execute() => AddKey(); }
                """,
            reference: MetadataReference.CreateFromFile(
                typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location));

        // act
        var ordinary = await leaf.Run(allowAuthoredErrors: true).AnalyzeAsync();
        var run = composed.Run(allowAuthoredErrors: true);
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal("FOAM103", Assert.Single(ordinary).Id);
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM103", issue.Id);
        Assert.Contains("'Shop.AddKey.Save'", issue.GetMessage());
        Assert.Contains(advice, issue.GetMessage(), StringComparison.OrdinalIgnoreCase);
        Assert.Single(run.Output.GetTypeByMetadataName("Shop.Steps")!.GetMembers("AddKey"));
    }

    [Fact]
    public async Task Generate_Should_RejectAPlanReturn_When_ItIsInTheCallbackRatherThanExecute()
    {
        // arrange
        var test = new CompilationTest(
            Imports
                + "\n"
                + """
                [Step] public sealed partial record PlanOnly { private IStep<int> Execute() => Number(); }
                [Step] public sealed partial record AddKey
                {
                    private IStep<int> Execute() => Save().Map(_ => 1);
                    private IStep<IStep<int>> Save() => Step(IStep<int> () => Number());
                }
                """);

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM103", diagnostic.Id);
        Assert.Equal("Shop.AddKey.Save", diagnostic.Properties["foam.step"]);
        Assert.Single(run.Output.GetTypeByMetadataName("Shop.Steps")!.GetMembers("PlanOnly"));
    }

    [Theory]
    [InlineData("IAsyncEnumerable<int>", "IAsyncEnumerable<int>")]
    [InlineData("ValueTask<int>?", "ValueTask<int>?")]
    [InlineData("(Task<int>, int)", "(Task<int>, int)")]
    [InlineData("Result<Task<int>>", "Task<int>")]
    public async Task Generate_Should_KeepTheValue_When_TheReturnTypeIsValidData(string returned, string value)
    {
        // arrange
        var outcome = returned.StartsWith("Result<", StringComparison.Ordinal) ? "Ok(Task.FromResult(1))" : "default!";
        var test = new CompilationTest(
            Imports
                + "\n"
                + $$"""
                [Step] public sealed partial record Plain { private {{returned}} Execute() => {{outcome}}; }
                [Step] public sealed partial record AddKey
                {
                    private IStep<int> Execute() => Save().Map(_ => 1);
                    private IStep<{{value}}> Save() => Step({{returned}} () => {{outcome}});
                }
                """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }
}
