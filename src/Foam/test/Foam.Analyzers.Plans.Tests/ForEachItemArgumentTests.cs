using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// The item of a ForEach over a step value has no type in C# before the factories exist. A generic step call that
/// takes the item gets its type argument from the other arguments, and C# can then infer another one.
/// </summary>
public sealed class ForEachItemArgumentTests
{
    private const string Source = """
        using System;
        using System.Linq;
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;
        using static Probe.SExtensions;

        namespace Probe;

        public static partial class S
        {
            [Step] public partial record Same<T>(T Value) { private T Execute() => Value; }
            [Step] public partial record Pick<T>(T A, T B) { private T Execute() => A; }
            [Step] public partial record Later<T>(T Value)
            {
                private async ValueTask<T> Execute() { await Task.Yield(); return Value; }
            }
            [Step] public partial record Show(object? Value) { private string Execute() => Value + ":" + Value?.GetType().Name; }
        }
        [Step] public partial record Caller(int Id) { private IStep<string> Execute() => {BODY}.Then(x => Show(x[0])); }
        """;

    [Theory]
    [InlineData("Same(new[] { 1L }).Then(items => ForEach(items, item => Pick(item, 0)))", "Pick(item, 0)")]
    [InlineData("Same(new[] { 1L }).Then(items => ParallelForEach(items, item => Pick(item, 0)))", "Pick(item, 0)")]
    [InlineData("Same(1L).Then(l => ForEach(new[] { l }, item => Pick(item, 0)))", "Pick(item, 0)")]
    [InlineData("Same(1L).Then(l => ParallelForEach(new[] { l }, item => Pick(item, 0)))", "Pick(item, 0)")]
    [InlineData("Same(new[] { 1L }).Then(items => ForEach(items, item => Pick(0, item)))", "Pick(0, item)")]
    [InlineData("Same(new[] { 1L }).Then(items => ForEach(items, item => Pick(b: 0, a: item)))", "Pick(b: 0, a: item)")]
    [InlineData("Same(new[] { 1L }).Then(items => ForEach(items, item => Pick(item + 1, 0)))", "Pick(item + 1, 0)")]
    [InlineData(
        "Same(new[] { (1, 2L) }).Then(items => ForEach(items, item => Pick(item.Item2, 0)))",
        "Pick(item.Item2, 0)")]
    [InlineData(
        "(from a in Same(new[] { 1L }) let b = a from r in ForEach(b, i => Pick(i, 0)) select r)",
        "Pick(i, 0)")]
    public void Generate_Should_AskForTheTypeArgument_When_TheItemDoesNotFitTheOtherArguments(string body, string call)
    {
        // act
        var run = new CompilationTest(Source.Replace("{BODY}", body)).Run(true);

        // assert
        var error = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM206", error.Id);
        Assert.Contains($"'{call}'", error.GetMessage());
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public Task Generate_Should_InferTheTypeOfTheItem_When_TheOwnerDeclaresTheSameTypeParameterName()
    {
        const string owner = """

            public static partial class S
            {
                [Step] public partial record Owner<T>(IStep<T> Child)
                {
                    private IStep<T> Execute()
                        => Child.Then(v => Later(new[] { 1 }).Then(a => ForEach(a, n => Later(n))).Map(x => v));
                }
            }
            """;
        return AuthoredResult.AssertSameAsync<string>(
            Source.Replace("{BODY}", "Owner(ForEach(new[] { \"a\" }, x => Same(x)))") + owner,
            "Probe.Caller");
    }

    [Theory]
    [InlineData("Same(new[] { 1L }).Then(items => ForEach(items, item => Pick<long>(item, 0)))")]
    [InlineData("Same(new[] { 1L }).Then(items => ForEach(items, item => Pick(item, 0L)))")]
    [InlineData("Same(new[] { 1 }).Then(items => ForEach(items, item => Pick(item, 0)))")]
    [InlineData("Same(new[] { 1 }).Then(items => ForEach(items, item => Pick(item, 0L)))")]
    [InlineData("Same(new[] { \"a\" }).Then(items => ForEach(items, item => Pick(item, (object)1)))")]
    [InlineData("ForEach(new[] { 1L }, item => Pick(item, 0))")]
    [InlineData(
        "Same(new[] { 1 }).Then(a => ForEach(a, i => Pick((Func<int, long>)(v => v), (int v) => i).Map(f => f(i))))")]
    public Task Generate_Should_Compose_When_TheItemFitsTheOtherArguments(string body)
        => AuthoredResult.AssertSameAsync<string>(Source.Replace("{BODY}", body), "Probe.Caller");
}
