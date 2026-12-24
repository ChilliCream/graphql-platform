using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public class UnwritableSlotTests
{
    [Theory]
    [InlineData("new[] { (y, new Payload::Library.Row(1)) }", "a.Length")]
    [InlineData("new[] { (A: y, B: new Payload::Library.Row(1)) }", "a[0].A")]
    [InlineData("Helpers.Box((y, new Payload::Library.Row(1)))", "a.Value.Item1")]
    [InlineData("Helpers.Optional((y, new Payload::Library.Row(1)))", "a.GetValueOrDefault().Item1")]
    [InlineData("Helpers.List((y, new Payload::Library.Row(1)))", "a.Count")]
    public void Generate_Should_ReportAtOk_When_ACompoundSlotHasAnUnresolvedElement(string value, string projection)
    {
        // arrange
        var reference = new CompilationTest("namespace Library; public record Row(int Value);", "Payload")
            .Run().EmitReference().WithAliases(["Payload"]);
        var test = new CompilationTest($$"""
            extern alias Payload;
            using Foam;
            using System.Collections.Generic;
            public sealed record Box<T>(T Value);
            public static class Helpers
            {
                public static Box<T> Box<T>(T value) => new(value);
                public static T? Optional<T>(T value) where T : struct => value;
                public static List<T> List<T>(T value) => new() { value };
            }
            [Step] public partial record A(int X) { private int Execute() => X; }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => Steps.A(1).Then(y => Flow.Ok({{value}})).Map(a => {{projection}});
            }
            """, reference: reference);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", issue.Id);
        Assert.Equal($"Flow.Ok({value})", issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(issue.Location.SourceSpan));
        Assert.Contains("cannot infer the value type of 'Flow.Ok'", issue.GetMessage());
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
    }

    // These controls also pass without the unresolved-slot guard: their value types are writable.
    [Theory]
    [InlineData("new[] { (y, 1) }")]
    [InlineData("new List<(int, int)> { (y, 1) }")]
    public void Generate_Should_KeepThePlan_When_ACompoundOkHasAnExplicitValueType(string value)
    {
        // arrange
        var test = new CompilationTest($$"""
            using System.Collections.Generic;
            using Foam;
            [Step] public partial record A(int X) { private int Execute() => X; }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => Steps.A(1)
                    .Then((int y) => Flow.Ok({{value}})).Map(a => a[0].Item1);
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("Flow.Ok((v, 1))", "t.Item1", 2)]
    [InlineData("Steps.Echo(Flow.Ok((v, 1)))", "t.Item1", 2)]
    [InlineData("Steps.Echo(Flow.Ok(Helpers.Box((Value, new Payload::Library.Row(1)))))", "t.Value.Item1", 3)]
    [InlineData("Flow.Ok(new[] { (v, new Payload::Library.Row(1)) })", "t[0].Item1", 2)]
    public async Task Generate_Should_RunTheClosedPlan_When_ACallUsesAnOpenGenericPlan(string child, string projection, int expected)
    {
        // arrange
        var payload = new CompilationTest("namespace Library; public record Row(int Value);", "Payload").Run();
        using var image = new MemoryStream();
        Assert.True(payload.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        var bytes = image.ToArray();
        var reference = MetadataReference.CreateFromImage(bytes).WithAliases(["Payload"]);
        var test = new CompilationTest($$"""
            extern alias Payload;
            using Foam;
            public sealed record Box<T>(T Value);
            public static class Helpers { public static Box<T> Box<T>(T value) => new(value); }
            [Step] public partial record A(int X) { private int Execute() => X; }
            [Step] public partial record Echo<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
            [Step] public partial record Gen<T>(IStep<T> Child, T Value)
            {
                private IStep<T> Execute() => Child.Then(v => {{child}}).Map(t => {{projection}});
            }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => Steps.Gen(Steps.A(1), 2).Map(x => x + 1);
            }
            """, reference: reference);

        // act
        var run = test.Run();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        await GenericCompositionTests.AssertRunsAsync(run, expected, bytes);
    }
}
