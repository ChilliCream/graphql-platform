using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// The value of a composition contains the <c>Error</c> type of a step. Foam generates that type, so C# does not know
/// it before the generator runs.
/// </summary>
public sealed class GeneratedErrorValueTests
{
    private const string Wrappers = """
        using Foam;

        namespace Lib;

        public sealed class Writable;
        public static partial class S
        {
            [Step] public partial record Carry<T>(IStep<T> Next) { private IStep<T> Execute() => Next; }
            [Step] public partial record Project<T>(IStep<T> Next) { private IStep<T> Execute() => Next.Map(v => v); }
            [Step] public partial record Tag<T, U>(IStep<T> Next, U Data) { private IStep<T> Execute() => Next; }
            [Step] public sealed partial record Allow([Ensures<Writable>] object Value) { private static bool IsWritable([Proves<Writable>] object value) => true; private IStep<Unit> Execute() => IsWritable(Value) ? Flow.Ok() : Flow.Error("unchecked"); }
            [Step] public partial record Write<T>([Requires<Writable>] T Value) { private T Execute() => Value; }
        }
        """;

    private const string Leaves = """
        using System.Collections.Generic;
        using Foam;
        using Lib;
        using static App.SExtensions;
        using static Foam.Flow;
        using static Lib.SExtensions;

        namespace App;

        public sealed record Denied(int Id);
        public static partial class S
        {
            [Step] public partial record Load(int Id) { private int Execute() => Id; }
            [Step] public partial record Deny(int Id) { private Result<int> Execute() => Id < 0 ? Error(new Denied(Id)) : Ok(Id); }
            [Step] public partial record GetErrors { private List<S.Deny.Error> Execute() => [default]; }
            [Step] public partial record GetArray { private S.Deny.Error[] Execute() => [default]; }
            [Step] public partial record FindError { private S.Deny.Error? Execute() => null; }
            [Step] public partial record CountErrors(List<S.Deny.Error> Errors) { private int Execute() => Errors.Count; }
        }
        """;

    [Theory]
    [InlineData("GetErrors().Carry().Map(y => y.Count)")]
    [InlineData("Carry(GetErrors()).Map(y => y.Count)")]
    [InlineData("GetErrors().Carry<List<S.Deny.Error>>().Map(y => y.Count)")]
    [InlineData("GetErrors().Tag(\"x\").Map(y => y.Count)")]
    [InlineData("GetErrors().Carry().Carry().Map(y => y.Count)")]
    [InlineData("GetErrors().Project().Map(y => y.Count)")]
    [InlineData("GetArray().Carry().Map(y => y.Length)")]
    [InlineData("FindError().Carry().Map(y => y is null ? 1 : 2)")]
    [InlineData("(Id > 0 ? GetErrors() : GetErrors()).Carry().Map(y => y.Count)")]
    [InlineData("GetErrors().Map(e => e).Carry().Map(y => y.Count)")]
    [InlineData("GetErrors().Carry().Then(e => CountErrors(e))")]
    [InlineData("from x in GetErrors().Carry() select x.Count")]
    [InlineData("from x in GetErrors() where Allow(x) from y in Write<List<S.Deny.Error>>(x) select y.Count")]
    [InlineData("from x in GetErrors().Carry() where Allow(x) from y in Write<List<S.Deny.Error>>(x) select y.Count")]
    public Task Generate_Should_BindTheWrapper_When_TheChildReturnsAGeneratedErrorType(string body)
        => AssertSameAsync(body);

    [Theory]
    [InlineData("Load(Id).Then(v => Ok(new List<S.Deny.Error>())).Map(p => p.Count)")]
    [InlineData("Load(Id).Then(v => Ok<List<S.Deny.Error>>(new List<S.Deny.Error>())).Map(p => p.Count)")]
    [InlineData("Load(Id).Map(v => new List<S.Deny.Error>()).Map(p => p.Count)")]
    [InlineData("Ok(new List<S.Deny.Error>()).Map(p => p.Count)")]
    [InlineData("Ok<List<S.Deny.Error>>(new()).Map(p => p.Count)")]
    [InlineData("Ok(new S.Deny.Error[2]).Map(p => p.Length)")]
    [InlineData("Ok(new List<S.Deny.Error>()).Then(e => CountErrors(e))")]
    [InlineData("Carry(Ok(new List<S.Deny.Error>())).Map(p => p.Count)")]
    [InlineData("from x in Ok(new List<S.Deny.Error>()) select x.Count")]
    [InlineData("from x in Ok(new List<S.Deny.Error>()) where Allow(x) from y in Write(x) select y.Count")]
    [InlineData("from v in Load(Id) let x = new List<S.Deny.Error>() where Allow(x) from y in Write(x) select y.Count")]
    [InlineData("from v in Load(Id) let x = new List<S.Deny.Error>() select x.Count + v")]
    [InlineData("Load(Id).Then(v => Ok((v, new List<S.Deny.Error>()))).Map(p => p.Item1)")]
    public Task Generate_Should_UseTheType_When_TheCompositionCreatesAGeneratedErrorType(string body)
        => AssertSameAsync(body);

    [Theory]
    [InlineData("from x in GetErrors().Carry() from y in Write<List<S.Deny.Error>>(x) select y.Count", "x")]
    [InlineData("from x in Ok(new List<S.Deny.Error>()) from y in Write(x) select y.Count", "x")]
    public async Task Generate_Should_RequireTheCheck_When_TheValueHasAGeneratedErrorType(string body, string value)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var (run, _) = StepPlacement.Run(Wrappers, Compose(body), isReferenced);
            var issue = Assert.Single(await run.AnalyzeAsync());

            // assert
            Assert.Equal("FOAM401", issue.Id);
            Assert.Contains($"with value '{value}'", issue.GetMessage(), StringComparison.Ordinal);
            Assert.DoesNotContain(
                run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
                static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        }
    }

    // No step of the project declares these types, so no generated code can name them.
    [Theory]
    [InlineData("Ok(new List<Nowhere>()).Map(p => p.Count)", "Ok(new List<Nowhere>())")]
    [InlineData("Ok(new List<Denied.Error>()).Map(p => p.Count)", "Ok(new List<Denied.Error>())")]
    public void Generate_Should_RejectTheValue_When_NoStepGeneratesTheType(string body, string rejected)
    {
        // act
        var (run, _) = StepPlacement.Run(Wrappers, Compose(body), isReferenced: false);

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        var text = issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken);
        Assert.Equal(("FOAM201", rejected), (issue.Id, text.ToString(issue.Location.SourceSpan)));
    }

    private static async Task AssertSameAsync(string body)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            await StepPlacement.AssertSameAsync<int>(Wrappers, Compose(body), isReferenced, "App.Caller", 5, -5);
        }
    }

    private static string Compose(string body)
        => $$"""
            {{Leaves}}
            [Step] public partial record Caller(int Id) { private IStep<int> Execute() => {{body}}; }
            """;
}
