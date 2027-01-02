using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Tests;

public sealed class HandlerRuleTests
{
    private const string Source = """
        using System;
        using Foam;
        using static Foam.Flow;
        using static Demo.SExtensions;
        namespace Demo;

        public sealed record Missing(bool Retry = false);
        public sealed record Denied;
        public sealed record Rejected;
        public readonly record struct MissingValue;
        public readonly record struct DeniedValue;

        public static partial class S
        {
            [Step] public sealed partial record LoadValue(bool Exists)
            {
                private Result<int> Execute() => Exists ? Error(new MissingValue()) : Error(new DeniedValue());
            }

            [Step] public sealed partial record LoadPair
            {
                private Result<(int Left, string Right)> Execute() => Error(new Missing());
            }

            [Step] public sealed partial record PairLeaf
            {
                private Result<(int First, string Second)> Execute() => Ok((1, "two"));
            }

            [Step] public sealed partial record LoadNullable
            {
                private Result<int?> Execute() => Error(new Missing());
            }

            [Step] public sealed partial record Load(bool Exists)
            {
                private Result<int> Execute() => Exists ? Error(new Missing()) : Error(new Denied());
            }

            [Step] public sealed partial record IntLeaf
            {
                private Result<int> Execute() => Ok(1);
            }

            [Step] public sealed partial record StringLeaf
            {
                private Result<string> Execute() => Ok("text");
            }

            [Step] public readonly partial record struct StructLoad(bool Exists)
            {
                private Result<int> Execute() => Exists ? Error(new Missing()) : Error(new Denied());
            }
        }
        """;

    [Theory]
    [InlineData("OrElse(_ => StringLeaf())", "FOAM308", "not a valid OrElse result", "Return a step of type 'int'")]
    [InlineData(
        "OrElse(error => error switch { Denied => new Rejected(), _ => error })",
        "FOAM308",
        "'new Rejected()'",
        "Error(...)")]
    [InlineData(
        "MapError(_ => StringLeaf())",
        "FOAM307",
        "returns a step from MapError",
        "Return the new error, Error(...), or the error itself.")]
    [InlineData(
        "OrElse(error => error switch { Missing => Ok(1) })",
        "FOAM310",
        "can fail with 'Demo.Denied'",
        "_ => error")]
    [InlineData(
        "MapError(error => error switch { Missing => new Rejected() })",
        "FOAM310",
        "can fail with 'Demo.Denied'",
        "_ => error")]
    public async Task ReportsOneTargetedErrorInsideAndOutsideSteps(
        string handler,
        string id,
        string message,
        string fix)
    {
        foreach (var insideStep in new[] { false, true })
        {
            var run = Make($"Load(true).{handler}", insideStep).Run();
            var diagnostic = Assert.Single(await run.AnalyzeAsync());
            Assert.Equal(id, diagnostic.Id);
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Equal("Steps.cs", diagnostic.Location.GetLineSpan().Path);
            Assert.Contains(message, diagnostic.GetMessage());
            Assert.Contains(fix, diagnostic.GetMessage());
            Assert.DoesNotContain(
                run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
                issue => issue.Severity == DiagnosticSeverity.Error);
        }
    }

    [Theory]
    [InlineData("OrElse(_ => IntLeaf())")]
    [InlineData("OrElse(_ => Ok(1))")]
    [InlineData("OrElse(_ => Error(new Rejected()))")]
    [InlineData("OrElse(error => Error(error))")]
    [InlineData("OrElse(error => error)")]
    [InlineData("OrElse(error => error switch { Missing => Ok(1), Denied => Error(new Rejected()) })")]
    [InlineData("MapError(_ => new Rejected())")]
    [InlineData("MapError(_ => Error(new Rejected()))")]
    [InlineData("MapError(error => Error(error))")]
    [InlineData("MapError(error => error)")]
    [InlineData("MapError(error => error switch { Missing => Error(error), Denied => new Rejected() })")]
    [InlineData("OrElse(error => error switch { Missing => Ok(1), var received => received })")]
    [InlineData("OrElse(error => error switch { Missing => Ok(1), Denied d => d })")]
    [InlineData("OrElse(error => error switch { Missing => Ok(1), Denied { } d => d })")]
    [InlineData("OrElse(error => error switch { Missing => Ok(1), (Denied d) => d })")]
    [InlineData("OrElse(error => error switch { Missing => Ok(1), Denied d => Error(d) })")]
    [InlineData(
        "OrElse(error => error switch { Missing m when m.Retry => IntLeaf(), Missing m => m, Denied => Ok(2) })")]
    [InlineData("MapError(error => error switch { Missing => new Rejected(), Denied d => d })")]
    [InlineData("MapError(error => error switch { Missing => new Rejected(), Denied { } d => d })")]
    [InlineData(
        "OrElse(error => error switch { Missing m => m switch { { Retry: true } => Ok(2), _ => Ok(1) }, _ => error })")]
    [InlineData(
        "OrElse(error => error switch { Missing m => m switch { { Retry: true } => m, _ => Ok(1) }, _ => error })")]
    [InlineData(
        "MapError(error => error switch { Missing m => m switch { { Retry: true } => new Rejected(), _ => m }, _ => error })")]
    [InlineData("OrElse(error => error switch { Missing m => (object)m, _ => Ok(1) })")]
    [InlineData("OrElse(error => error switch { Missing => Ok(1), var received => (object)received })")]
    [InlineData("OrElse(error => (object)error)")]
    [InlineData("MapError(error => error switch { Missing m => (object)m, _ => error })")]
    [InlineData("OrElse(error => error switch { Missing m and not null => m, _ => Ok(1) })")]
    [InlineData("OrElse(error => error switch { (Missing m) and not null => m, _ => Ok(1) })")]
    [InlineData("OrElse(error => error switch { Missing m and { Retry: true } => m, _ => Ok(1) })")]
    [InlineData("OrElse(error => error switch { Missing m and not null when m.Retry => m, _ => Ok(1) })")]
    public async Task AcceptsAllowedResultsInsideAndOutsideSteps(string handler)
    {
        foreach (var insideStep in new[] { false, true })
        {
            var run = Make($"Load(true).{handler}", insideStep).Run();
            Assert.Empty(await run.AnalyzeAsync());
            Assert.DoesNotContain(
                (
                    await run
                        .Output.WithAnalyzers(FoamAnalyzerSet.All)
                        .GetAllDiagnosticsAsync(TestContext.Current.CancellationToken)),
                issue => issue.Severity >= DiagnosticSeverity.Warning);
        }
    }

    [Theory]
    [InlineData("LoadValue(true).OrElse(error => error switch { MissingValue => Ok(1), DeniedValue d => d })", "d")]
    [InlineData(
        "Load(true).OrElse(error => error switch { Missing { Retry: var retry } => retry, _ => error })",
        "retry")]
    public async Task RejectsADesignationThatIsNotTheReceivedErrorItself(string expression, string result)
    {
        foreach (var insideStep in new[] { false, true })
        {
            var run = Make(expression, insideStep).Run();
            var diagnostic = Assert.Single(await run.AnalyzeAsync());
            Assert.Equal("FOAM308", diagnostic.Id);
            Assert.Contains($"'{result}'", diagnostic.GetMessage());
        }
    }

    [Theory]
    [InlineData("OrElse(error => { switch (error) { case Missing m: return m; default: return Ok(1); } })")]
    [InlineData(
        "OrElse(error => { switch (error) { case Missing m when m.Retry: return m; default: return Ok(1); } })")]
    [InlineData("OrElse(error => { switch (error) { case Missing m: return (object)m; default: return Ok(1); } })")]
    [InlineData(
        "OrElse(error => { switch (error) { case Missing m: case Denied: return error; default: return Ok(1); } })")]
    [InlineData("OrElse(error => error is Missing m ? m : Ok(1))")]
    [InlineData("OrElse(error => error is Missing m && m.Retry ? m : Ok(1))")]
    [InlineData("OrElse(error => error is Missing m ? (object)m : Ok(1))")]
    [InlineData("OrElse(error => error is not Missing m ? Ok(1) : m)")]
    [InlineData("MapError(error => { switch (error) { case Missing m: return m; default: return error; } })")]
    [InlineData("MapError(error => error is Missing m ? m : error)")]
    public async Task AcceptsEveryAliasFormInFluentChains(string handler)
    {
        var run = Make($"Load(true).{handler}", insideStep: false).Run();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.DoesNotContain(
            (
                await run
                    .Output.WithAnalyzers(FoamAnalyzerSet.All)
                    .GetAllDiagnosticsAsync(TestContext.Current.CancellationToken)),
            issue => issue.Severity >= DiagnosticSeverity.Warning);
    }

    // A plan has no node for a block lambda or for a test on the error outside a switch.
    [Theory]
    [InlineData("OrElse(error => { switch (error) { case Missing m: return m; default: return Ok(1); } })", "FOAM201")]
    [InlineData("OrElse(error => error is Missing m ? m : Ok(1))", "FOAM306")]
    [InlineData("OrElse(error => error is not Missing m ? Ok(1) : m)", "FOAM306")]
    [InlineData("OrElse(error => ((object)error) switch { Missing => Ok(1), _ => error })", "FOAM306")]
    [InlineData("MapError(error => ((object)error) switch { Missing => new Rejected(), _ => error })", "FOAM306")]
    [InlineData(
        "OrElse(error => error switch { var received => ((object)received) switch { Missing => Ok(1), _ => received } })",
        "FOAM306")]
    [InlineData("OrElse(error => Error((object)error))", "FOAM306")]
    public async Task ReportsTheAliasFormsThatAPlanCannotComposeInsideSteps(string handler, string id)
    {
        var run = Make($"Load(true).{handler}", insideStep: true).Run();
        var diagnostic = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal(id, diagnostic.Id);
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            issue => issue.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData(
        "Load(true).OrElse(error => { switch (error) { case Missing { Retry: var retry }: return retry; default: return Ok(1); } })",
        "retry")]
    [InlineData(
        "LoadValue(true).OrElse(error => { switch (error) { case DeniedValue d: return d; default: return Ok(1); } })",
        "d")]
    [InlineData("LoadValue(true).OrElse(error => error is DeniedValue d ? d : Ok(1))", "d")]
    [InlineData(
        "Load(true).OrElse(error => { var other = new Rejected(); switch (other) { case Rejected r: return r; default: return Ok(1); } })",
        "r")]
    public async Task RejectsAFluentDesignationThatIsNotTheReceivedErrorItself(string expression, string result)
    {
        var diagnostic = Assert.Single(await Make(expression, insideStep: false).Run().AnalyzeAsync());
        Assert.Equal("FOAM308", diagnostic.Id);
        Assert.Contains($"'{result}'", diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("Load(true)?.OrElse(_ => StringLeaf())", "FOAM308")]
    [InlineData("Load(true)?.OrElse(_ => StringLeaf())?.Map(x => x)", "FOAM308")]
    [InlineData("Load(true)?.Map(x => x)?.OrElse(_ => StringLeaf())", "FOAM308")]
    [InlineData("Load(true)?.MapError(_ => StringLeaf())", "FOAM307")]
    [InlineData("Load(true)?.OrElse(error => error switch { Missing => Ok(1) })", "FOAM310")]
    [InlineData(
        "((S.StructLoad?)new S.StructLoad(true))?.OrElse(error => error switch { Missing => Ok(1) })!",
        "FOAM310")]
    public async Task ChecksAHandlerCalledThroughConditionalAccess(string expression, string id)
    {
        var diagnostic = Assert.Single(await Make(expression, insideStep: false).Run().AnalyzeAsync());
        Assert.Equal(id, diagnostic.Id);
        Assert.DoesNotContain("errors that Foam does not know", diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("error => { error = new Rejected(); return error; }", "error", "error")]
    [InlineData("error => { error ??= new Rejected(); return error; }", "error", "error")]
    [InlineData("error => { int count; (error, count) = (new Rejected(), 1); return error; }", "error", "error")]
    [InlineData("error => { Local.Replace(ref error); return error; }", "error", "error")]
    [InlineData("error => { ref var slot = ref error; slot = new Rejected(); return error; }", "error", "error")]
    [InlineData("error => { error = new Denied(); return error is Denied d ? d : Ok(1); }", "d", "error")]
    [InlineData("error => { if (error is Missing m) { m = new Missing(); return m; } return Ok(1); }", "m", "m")]
    [InlineData(
        "error => { switch (error) { case Missing m: (m) = new(); return m; default: return Ok(1); } }",
        "m",
        "m")]
    public async Task RejectsAnErrorThatTheHandlerAssigns(string handler, string result, string assigned)
    {
        var run = Make($"Load(true).OrElse({handler})", insideStep: false).Run();

        var diagnostic = Assert.Single(await run.AnalyzeAsync());

        Assert.Equal("FOAM308", diagnostic.Id);
        Assert.Contains($"'{result}'", diagnostic.GetMessage());
        Assert.Contains(
            $"The handler assigns '{assigned}', so it may not be the received error.",
            diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("error => { error = new Rejected(); return Error(error); }")]
    [InlineData("error => { var copy = error; copy = new Rejected(); return error; }")]
    [InlineData("error => { Local.Read(in error); return error; }")]
    [InlineData("error => { var pair = (error, 1); return error; }")]
    public async Task AcceptsAHandlerThatLeavesTheReceivedErrorInPlace(string handler)
    {
        Assert.Empty(await Make($"Load(true).OrElse({handler})", insideStep: false).Run().AnalyzeAsync());
    }

    [Theory]
    [InlineData("Load(true).Map(x => x).OrElse(error => error switch { Missing => Ok(1) })")]
    [InlineData("Load(true).Map(x => x).MapError(error => error switch { Missing => new Rejected() })")]
    public async Task RequiresCatchAllAfterTheFluentSourceLosesItsErrorMarker(string expression)
    {
        var diagnostic = Assert.Single(await Make(expression, insideStep: false).Run().AnalyzeAsync());
        Assert.Equal("FOAM310", diagnostic.Id);
        Assert.Contains("can fail with errors that Foam does not know", diagnostic.GetMessage());
    }

    [Fact]
    public async Task RequiresCatchAllWhenTheSourceContractNamesANullErrorArray()
    {
        var run = new CompilationTest(
            Source
                + """

                [StepContract((Type[])null!)]
                public sealed class Manual : IStep<int>
                {
                    private static readonly Plan<Manual, int> s_plan = new(
                        PlanNode.LeafAsync<Manual, int>(
                            static (ref step, context) => step.Execute(context),
                            CallContract.Empty,
                            []));

                    IPlan<int> IStep<int>.Plan => s_plan;

                    private System.Threading.Tasks.ValueTask<Result<int>> Execute(StepContext context)
                        => new(Error(new Missing()));
                }

                public static class Client
                {
                    public static IStep<int> Run() => new Manual().OrElse(error => error switch { Missing => Ok(1) });
                }
                """).Run();

        var diagnostic = Assert.Single(await run.AnalyzeAsync());

        Assert.Equal("FOAM310", diagnostic.Id);
        Assert.Contains("can fail with errors that Foam does not know", diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("Load(true).OrElse(Handle)")]
    [InlineData("Load(true).MapError(Handler)")]
    [InlineData("Load(true).OrElse(IntLeaf())")]
    [InlineData("Local.OrElse(Load(true), _ => new Rejected())")]
    public async Task IgnoresNonInlineHandlersAndUnrelatedMethods(string expression)
    {
        var run = Make(expression, insideStep: false).Run();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.DoesNotContain(
            (
                await run
                    .Output.WithAnalyzers(FoamAnalyzerSet.All)
                    .GetAllDiagnosticsAsync(TestContext.Current.CancellationToken)),
            issue => issue.Severity >= DiagnosticSeverity.Warning);
    }

    [Theory]
    [InlineData("LoadValue(true).OrElse(error => error switch { MissingValue => Ok(1) })", "DeniedValue")]
    [InlineData("LoadValue(true).MapError(error => error switch { MissingValue => new Rejected() })", "DeniedValue")]
    [InlineData("Load(true).OrElse(error => error switch { Missing { Retry: true } => Ok(1) })", "Denied")]
    [InlineData("Load(true).MapError(error => error switch { Missing { Retry: true } => new Rejected() })", "Denied")]
    public async Task ReportsOnlyDeclaredCasesThatCannotMatchAnyArm(string expression, string missing)
    {
        foreach (var insideStep in new[] { false, true })
        {
            var run = Make(expression, insideStep).Run();
            var diagnostic = Assert.Single(await run.AnalyzeAsync());
            Assert.Equal("FOAM310", diagnostic.Id);
            Assert.Contains($"can fail with 'Demo.{missing}'", diagnostic.GetMessage());
        }
    }

    [Theory]
    [InlineData("OrElse", "IOther", "Ok(70)", false)]
    [InlineData("OrElse", "IOther", "Ok(70)", true)]
    [InlineData("OrElse", "Derived", "Ok(70)", false)]
    [InlineData("OrElse", "Derived", "Ok(70)", true)]
    [InlineData("MapError", "IOther", "new Other()", false)]
    [InlineData("MapError", "Derived", "new Other()", true)]
    public async Task Analyze_Should_ReportFOAM310_When_AnArmCannotCoverTheConcreteError(
        string handler,
        string pattern,
        string replacement,
        bool insideStep)
    {
        // arrange
        var test = MakeConcreteErrorSwitch(handler, $"{pattern} => {replacement}", insideStep);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        var issue = Assert.Single(diagnostics);
        Assert.Equal("FOAM310", issue.Id);
        Assert.Equal(
            $"The switch in '{handler}' has no arm for 'Bad'. 'new Fail()' can fail with 'Bad'. "
                + "Add a last arm: '_ => error'. See https://chillicream.com/docs/foam/diagnostics/foam310 "
                + "or docs/diagnostics/foam310.md in the Foam package.",
            issue.GetMessage());
    }

    [Theory]
    [InlineData("Bad => Ok(70)")]
    [InlineData("Root => Ok(70)")]
    [InlineData("ICommon => Ok(70)")]
    [InlineData("Derived => Ok(70), _ => error")]
    public async Task Analyze_Should_AcceptTheSwitch_When_AnArmCoversTheConcreteError(string arms)
    {
        // arrange
        var test = MakeConcreteErrorSwitch("OrElse", arms, insideStep: true);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LeavesPartiallyCoveredCasesToTheCompiler(bool insideStep)
    {
        var run = Make(
                "Load(true).OrElse(error => error switch { Missing { Retry: true } => Ok(1), Denied => Ok(2) })",
                insideStep)
            .Run();
        Assert.Empty(await run.AnalyzeAsync());
        var diagnostics = await run
            .Output.WithAnalyzers(FoamAnalyzerSet.All)
            .GetAllDiagnosticsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(
            "CS8509",
            Assert.Single(diagnostics.Where(issue => issue.Severity >= DiagnosticSeverity.Warning)).Id);
    }

    [Theory]
    [InlineData("error => { error = new Denied(); return error switch { Missing => Ok(1) }; }", false, "")]
    [InlineData("error => { error = new Denied(); return error switch { Missing => Ok(1) }; }", true, "FOAM201")]
    [InlineData("error => (error = new Denied()) switch { Missing => Ok(1) }", true, "FOAM306")]
    public async Task ReportsNoIncompleteSwitchForAParameterThatTheHandlerAssigns(
        string handler,
        bool insideStep,
        string id)
    {
        var run = Make($"Load(true).OrElse({handler})", insideStep).Run();

        var diagnostics = await run.AnalyzeAsync();

        Assert.Equal(id, string.Join(",", diagnostics.Select(diagnostic => diagnostic.Id)));
        Assert.Equal(
            "CS8509",
            Assert
                .Single(
                    run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
                    issue => issue.Severity >= DiagnosticSeverity.Warning)
                .Id);
    }

    [Theory]
    [InlineData("Load(true).OrElse(_ => StringLeaf().Map(x => x))", "int", "StringLeaf().Map(x => x)")]
    [InlineData(
        "Load(true).OrElse(error => error switch { Denied => IntLeaf().Map(x => x.ToString()), _ => error })",
        "int",
        "IntLeaf().Map(x => x.ToString())")]
    [InlineData(
        "LoadPair().OrElse(_ => Ok((First: 1, Second: 2)))",
        "(int Left, string Right)",
        "Ok((First: 1, Second: 2))")]
    [InlineData("LoadNullable().OrElse(_ => IntLeaf())", "int?", "IntLeaf()")]
    [InlineData("Load(true).OrElse(_ => LoadNullable())", "int", "LoadNullable()")]
    [InlineData("Load(true).OrElse(_ => new Rejected()).Map(x => x.ToString())", "int|string", "new Rejected()")]
    public async Task RejectsTheCompleteWrongRecoveryResult(string expression, string types, string result)
    {
        var parts = types.Split('|');
        foreach (var insideStep in new[] { false, true })
        {
            var run = Make(expression, insideStep, parts[^1]).Run();
            var diagnostic = Assert.Single(await run.AnalyzeAsync());
            Assert.Equal("FOAM308", diagnostic.Id);
            Assert.Contains($"'{result}'", diagnostic.GetMessage());
            var message = diagnostic.GetMessage();
            Assert.DoesNotContain("global::", message);
            Assert.Contains($"Return a step of type '{parts[0]}'", message);
            Assert.DoesNotContain(
                run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
                issue => issue.Severity == DiagnosticSeverity.Error);
        }
    }

    [Theory]
    [InlineData("Load(true).OrElse(_ => IntLeaf().Map(x => x))", "int")]
    [InlineData("LoadPair().OrElse(_ => PairLeaf())", "(int, string)")]
    [InlineData("LoadNullable().OrElse(_ => Ok<int?>(1))", "int?")]
    public async Task AcceptsMatchingRecoveryResultIdentities(string expression, string resultType)
    {
        foreach (var insideStep in new[] { false, true })
        {
            var run = Make(expression, insideStep, resultType).Run();
            Assert.Empty(await run.AnalyzeAsync());
            run.AssertValid();
        }
    }

    [Theory]
    [InlineData("_ => o++ > 0 ? IntLeaf() : Ok(0)")]
    [InlineData("error => error switch { Missing when o++ > 0 => IntLeaf(), _ => error }")]
    public void RejectsCapturedWritesInOrElseChoices(string handler)
    {
        var run = Make($"IntLeaf().Then(o => Load(true).OrElse({handler}))", insideStep: true).Run();

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", diagnostic.Id);
        Assert.Equal(
            "o++",
            diagnostic
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
        Assert.DoesNotContain(
            run.Result.GeneratedSources,
            source => source.HintName == "Foam.PlanNodes.Demo.Recover.0.g.cs");
    }

    private static CompilationTest MakeConcreteErrorSwitch(string handler, string arms, bool insideStep)
        => new(
            $$"""
            using Foam;
            using static Foam.Flow;
            #pragma warning disable CS8509

            public interface ICommon;
            public interface IOther;
            public record Root;
            public record Bad(int Id) : Root, ICommon;
            public record Derived(int Id) : Bad(Id), IOther;
            public sealed record Other;

            [Step] public sealed partial record Fail
            {
                private Result<int> Execute() => Error(new Bad(1));
            }

            {{(insideStep ? "[Step]" : "")}}
            public sealed partial record Run
            {
                {{(insideStep ? "private" : "public")}} IStep<int> Execute()
                    => new Fail().{{handler}}(error => error switch { {{arms}} });
            }
            """);

    private static CompilationTest Make(string expression, bool insideStep, string resultType = "int")
        => new(
            Source
                + "\n"
                + (
                    insideStep
                        ? $$"""
                        [Step] public sealed partial record Recover
                        {
                            private IStep<{{resultType}}> Execute() => {{expression}};
                        }
                        """
                        : $$"""
                        public static class Client
                        {
                            public static IStep<{{resultType}}> Run() => {{expression}};
                            private static object Handle(object error) => StringLeaf();
                            private static readonly Func<object, object> Handler = Handle;
                        }

                        public static class Local
                        {
                            public static IStep<T> OrElse<T>(IStep<T> source, Func<object, object> handler) => source;
                            public static void Replace(ref object error) => error = new Rejected();
                            public static void Read(in object error) { }
                        }
                        """));
}
