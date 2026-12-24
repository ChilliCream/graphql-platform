using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Tests;

public sealed class ErrorSwitchTests
{
    private const string Source = """
        using Foam;
        using static Foam.Flow;
        namespace Demo;
        public record Missing;
        public record Offline(bool Retry);
        public record Denied;
        public record Other;
        public record Hidden : Missing;
        [Step] public partial record Load(int Id)
        {
            private Result<int> Execute() => Id switch
            {
                1 => Error(new Hidden()),
                2 => Error(new Offline(true)),
                _ => Error(new Denied())
            };
        }
        """;

    // The missing-case rule does not replace C# diagnostics for guards and impossible arms.
    [Theory]
    [InlineData("Missing => Ok(1), Offline => Ok(2), Denied => Ok(3)", null, null)]
    [InlineData("Missing => Ok(1), Offline => Ok(2)", "FOAM310", "Denied")]
    [InlineData("Missing => Ok(1), Offline e when e.Retry => Ok(2), Denied => Ok(3)", "CS8846", null)]
    [InlineData(
        "Missing => Ok(1), Offline { Retry: true } => Ok(2), Offline { Retry: false } => Ok(4), Denied => Ok(3)",
        null,
        null)]
    [InlineData("Other => Ok(1), _ => error", "CS8121", "SourceErrors1")]
    // Guard: holds before and after whole-error switch checking.
    [InlineData("Missing => Ok(1), Hidden => Ok(2), _ => error", "CS8510", null)]
    [InlineData("Missing => Id switch { 1 => Ok(1) }, _ => error", "CS8509", null)]
    [InlineData(
        "Missing => error switch { Missing => Ok(1), Offline => Ok(2), Denied => Ok(3) }, _ => error",
        null,
        null)]
    [InlineData("Missing => error switch { Missing => Ok(1), Offline => Ok(2) }, _ => error", "CS8509", "Denied")]
    [InlineData("Missing => Ok(1), var e when Id > 0 => e", "CS8846", null)]
    public async Task Analyze_Should_ReportTheCompilerResult_When_AnOrElseSwitchIsCopied(
        string arms,
        string? id,
        string? message)
    {
        // arrange
        var test = Make($"OrElse(error => error switch {{ {arms} }})");

        // act
        var run = test.Run();
        var diagnostics = await Diagnostics(run);

        // assert
        if (id is null)
        {
            Assert.Empty(diagnostics);
        }
        else if (id == "CS8510")
        {
            Assert.NotEmpty(diagnostics);
            Assert.All(diagnostics, diagnostic => Assert.Equal(id, diagnostic.Id));
            var text = run.Input.SyntaxTrees.Single().GetText(TestContext.Current.CancellationToken);
            var line = Assert.Single(text.Lines, line => line.ToString().Contains(arms, StringComparison.Ordinal));
            var expectedColumn = line.ToString().IndexOf("Hidden =>", StringComparison.Ordinal);
            Assert.True(expectedColumn >= 0);
            Assert.Contains(
                diagnostics,
                diagnostic =>
                {
                    var span = diagnostic.Location.GetMappedLineSpan();
                    return span.Path == "Steps.cs"
                        && span.StartLinePosition == new LinePosition(line.LineNumber, expectedColumn);
                });
        }
        else
        {
            var diagnostic = Assert.Single(diagnostics);
            Assert.Equal(id, diagnostic.Id);
            Assert.Equal("Steps.cs", diagnostic.Location.GetMappedLineSpan().Path);
            if (message is not null)
            {
                Assert.Contains(message, diagnostic.GetMessage());
            }
        }
    }

    [Theory]
    [InlineData("OrElse(error => error switch { var e => e })")]
    [InlineData("MapError(error => error switch { var e => e })")]
    [InlineData("MapError(error => (object)(error switch { Missing => new Other(), _ => error }))")]
    [InlineData(
        "MapError(error => error switch { Missing => new Other(), Offline => new Other(), Denied => new Other() })")]
    [InlineData("OrElse((error => error switch { Missing => Ok(1), Offline => Ok(2), Denied => Ok(3) }))")]
    // Guard: holds before and after whole-error switch checking.
    [InlineData("OrElse(error => error switch { _ => (Result<int>)Error(new Other()) })")]
    // Guard: holds before and after whole-error switch checking.
    [InlineData("OrElse(_ => Ok(1))")]
    [InlineData("MapError(error => error switch { _ => Error(new Other()) })")]
    [InlineData("OrElse(error => error switch { _ => Error(new Other()) })")]
    public async Task Analyze_Should_AcceptTheHandler_When_ItUsesAWholeErrorForm(string handler)
    {
        // arrange
        var test = Make(handler);

        // act
        var diagnostics = await Diagnostics(test.Run());

        // assert
        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("OrElse(error => Ok(error.GetHashCode()))", "FOAM306", "uses the error 'error' directly")]
    [InlineData("MapError(error => error switch { var e => e.GetType() })", "FOAM306", "uses the error 'e' directly")]
    [InlineData("MapError(error => error switch { _ => Steps.Load(Id) })", "FOAM307", "returns a step from MapError")]
    [InlineData(
        "OrElse(error => error switch { Missing => error, _ => new Other() })",
        "FOAM308",
        "is not a valid OrElse result")]
    public async Task Analyze_Should_ReportTheHandlerRule_When_TheErrorOrResultIsUsedIncorrectly(
        string handler,
        string id,
        string message)
    {
        // arrange
        var test = Make(handler);

        // act
        var diagnostics = await Diagnostics(test.Run());

        // assert
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(id, diagnostic.Id);
        Assert.Contains(message, diagnostic.GetMessage());
    }

    // Guard: holds before and after whole-error switch checking.
    [Fact]
    public async Task Analyze_Should_KeepTheAuthoredWarning_When_ThePlanIsRejected()
    {
        // arrange
        var test = new CompilationTest(
            Source
                + """

                [Step] public partial record Read(int Id)
                {
                    private IStep<int> Execute()
                    {
                        System.Console.WriteLine(Id);
                        return Steps.Load(Id).OrElse(error => error switch { Missing => Ok(1) });
                    }
                }
                """);

        // act
        var diagnostics = await Diagnostics(test.Run());

        // assert
        Assert.Equal(["CS8509", "FOAM211"], diagnostics.Select(d => d.Id).Order());
    }

    // Guard: holds before and after whole-error switch checking.
    [Fact]
    public async Task Analyze_Should_KeepAnOrdinaryWarning_When_TheSwitchIsOutsideAnErrorHandler()
    {
        // arrange
        var test = new CompilationTest(
            Source
                + """

                public class Ordinary { public int Read(int value) => value switch { 1 => 1 }; }
                """);

        // act
        var diagnostics = await Diagnostics(test.Run());

        // assert
        Assert.Equal("CS8509", Assert.Single(diagnostics).Id);
    }

    [Fact]
    public async Task Analyze_Should_RenderTheSwitchFix_When_OrElseReceivesAStep()
    {
        // arrange
        var test = new CompilationTest(
            Source
                + """

                [Step] public partial record Single
                {
                    private Result<int> Execute() => Error(new Missing());
                }
                [Step] public partial record Read
                {
                    private IStep<int> Execute() => Steps.Single().OrElse(Ok(1));
                }
                """);

        // act
        var diagnostics = await Diagnostics(test.Run());

        // assert
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM304", diagnostic.Id);
        Assert.Equal(
            "Steps.Single().OrElse(error => error switch { global::Demo.Missing => Ok(1), _ => error })",
            diagnostic.Properties["foam.fix"]);
    }

    // Guard: holds before and after whole-error switch checking.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_SilenceTheCopiedWarning_When_TheAuthoredWarningIsDisabled(bool pragma)
    {
        // arrange
        var test = Make(
            "OrElse(error => error switch { Missing => Ok(1), Offline e when e.Retry => Ok(2), Denied => Ok(3) })",
            pragma ? "#pragma warning disable CS8509" : "");
        if (!pragma)
        {
            test.SetOptions(test.Compilation.Options.WithSyntaxTreeOptionsProvider(new AuthoredWarningOptions()));
        }

        // act
        var diagnostics = await Diagnostics(test.Run());

        // assert
        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Analyze_Should_ReportFOAM310_When_TheSourceErrorContractIsOpen()
    {
        // arrange
        var test = new CompilationTest(
            Source
                + """

                [Step] public partial record Open(object Payload, int Id)
                {
                    private IStep<int> Execute() => Steps.Load(Id).MapError(_ => Payload);
                }
                [Step] public partial record Read(object Payload, int Id)
                {
                    private IStep<int> Execute() => Steps.Open(Payload, Id).OrElse(error => error switch { Missing => Ok(1) });
                }
                """);

        // act
        var run = test.Run();
        var diagnostics = await Diagnostics(run);

        // assert
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM310", diagnostic.Id);
        Assert.Same(run.Input.SyntaxTrees.Single(), diagnostic.Location.SourceTree);
        Assert.DoesNotContain(run.Output.SyntaxTrees, tree => tree.FilePath.Contains("Foam.PlanNodes.Demo.Read."));
    }

    [Theory]
    [InlineData("Missing => new Other(), Offline => new Other()", "FOAM310")]
    [InlineData("Missing => new Other(), Offline e when e.Retry => new Other(), Denied => new Other()", "CS8846")]
    public async Task Analyze_Should_ReportOnlyTheMappedWarning_When_MapErrorIsIncomplete(string arms, string id)
    {
        // arrange
        var test = Make($"MapError(error => error switch {{ {arms} }})");

        // act
        var diagnostics = await Diagnostics(test.Run());

        // assert
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(id, diagnostic.Id);
        if (id == "FOAM310")
        {
            Assert.Same(test.Compilation.SyntaxTrees.Single(), diagnostic.Location.SourceTree);
        }
        else
        {
            Assert.Contains("Foam.PlanNodes.", diagnostic.Location.SourceTree!.FilePath);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_SilenceTheCopiedWarning_When_OnlyTheCopyIdIsDisabled(bool pragma)
    {
        // arrange
        var test = Make(
            "OrElse(error => error switch { Missing => Ok(1), Offline e when e.Retry => Ok(2), Denied => Ok(3) })",
            pragma ? "#pragma warning disable CS8846" : "");
        if (!pragma)
        {
            test.SetOptions(
                test.Compilation.Options.WithSyntaxTreeOptionsProvider(new AuthoredWarningOptions("CS8846")));
        }

        // act
        var diagnostics = await Diagnostics(test.Run());

        // assert
        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Analyze_Should_KeepTheAlias_When_AClosedErrorTypeIsAliasOnly()
    {
        // arrange
        var library = new CompilationTest("namespace External; public sealed record Missing;", "External");
        var reference = library.Run().EmitReference().WithAliases(["AL"]);
        var test = new CompilationTest(
            """
            extern alias AL;
            using Foam;
            using static Foam.Flow;
            namespace Demo;
            [Step] public partial record Load
            {
                private Result<int> Execute() => Error(new AL::External.Missing());
            }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => Steps.Load().OrElse(error => error switch { AL::External.Missing => Ok(1) });
            }
            """,
            reference: reference);

        // act
        var diagnostics = await Diagnostics(test.Run());

        // assert
        Assert.Empty(diagnostics);
    }

    // Guard: holds before and after whole-error switch checking.
    [Fact]
    public async Task Analyze_Should_KeepTheNamingRule_When_TheSourceDeclaresAPrivateError()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            using static Demo.Steps;
            namespace Demo;
            [Step] public partial record Load
            {
                private sealed record Missing;
                private Result<int> Execute() => Error(new Missing());
            }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => Load().OrElse(error => error switch { _ => error });
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(diagnostics);
        Assert.Equal("FOAM222", issue.Id);
        Assert.Equal(
            "Error(new Missing())",
            run.Input.SyntaxTrees.Single()
                .GetText(TestContext.Current.CancellationToken)
                .ToString(issue.Location.SourceSpan));
    }

    [Theory]
    [InlineData("var e when Id > 0 => e", "CS8846", ReportDiagnostic.Hidden)]
    [InlineData("var e when Id > 0 => e", "CS8846", ReportDiagnostic.Info)]
    [InlineData(
        "Missing => Ok(1), Offline e when e.Retry => Ok(2), Denied => Ok(3)",
        "CS8509",
        ReportDiagnostic.Hidden)]
    [InlineData("Missing => Ok(1), Offline e when e.Retry => Ok(2), Denied => Ok(3)", "CS8509", ReportDiagnostic.Info)]
    [InlineData(
        "Missing => Ok(1), Offline e when e.Retry => Ok(2), Denied => Ok(3)",
        "CS8846",
        ReportDiagnostic.Hidden)]
    [InlineData("Missing => Ok(1), Offline e when e.Retry => Ok(2), Denied => Ok(3)", "CS8846", ReportDiagnostic.Info)]
    public async Task Analyze_Should_SilenceTheCopiedWarning_When_EitherIdIsConfiguredBelowWarning(
        string arms,
        string id,
        ReportDiagnostic severity)
    {
        // arrange
        var test = Make($"OrElse(error => error switch {{ {arms} }})");
        test.SetOptions(
            test.Compilation.Options.WithSyntaxTreeOptionsProvider(new AuthoredWarningOptions(id, severity)));

        // act
        var diagnostics = await Diagnostics(test.Run());

        // assert
        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Analyze_Should_ReportFOAM310_When_AnErrorSwitchOverUnknownErrorsHasNoCatchAll()
    {
        // arrange
        var test = MakeOpen("MapError(error => error switch { Missing => new Other() })");

        // act
        var run = test.Run();
        var diagnostics = await Diagnostics(run);

        // assert
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM310", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Same(run.Input.SyntaxTrees.Single(), diagnostic.Location.SourceTree);
        Assert.Equal(
            "switch",
            diagnostic
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
        Assert.DoesNotContain(run.Output.SyntaxTrees, tree => tree.FilePath.Contains("Foam.PlanNodes.Demo.Read."));
    }

    private const string HandwrittenCall = "new Handwritten()";
    private const string ImportedCall = "Producer.Steps.Opened()";
    private const string WrapperCall = "Steps.PassThrough(new Handwritten())";

    [Theory]
    [InlineData("MapError", false, HandwrittenCall)]
    [InlineData("MapError", true, HandwrittenCall)]
    [InlineData("OrElse", false, HandwrittenCall)]
    [InlineData("OrElse", true, HandwrittenCall)]
    [InlineData("MapError", false, ImportedCall)]
    [InlineData("MapError", true, ImportedCall)]
    [InlineData("OrElse", false, ImportedCall)]
    [InlineData("OrElse", true, ImportedCall)]
    [InlineData("MapError", false, WrapperCall)]
    [InlineData("MapError", true, WrapperCall)]
    [InlineData("OrElse", false, WrapperCall)]
    [InlineData("OrElse", true, WrapperCall)]
    public async Task Analyze_Should_ReplaceGuardedDiscardWarnings_When_TheSourceHasUnknownErrors(
        string operation,
        bool query,
        string source)
    {
        // arrange
        var reference = OpenProducer(source)?.EmitReference();
        var test = MakeOpen(
            $"{operation}(error => error switch {{ _ when Check() => error }})",
            query,
            source,
            reference);

        // act
        var diagnostics = await Diagnostics(test.Run());

        // assert
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM310", diagnostic.Id);
        Assert.Contains($"The switch in '{operation}' has no arm for unknown errors.", diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("MapError", "new Other()", false, HandwrittenCall)]
    [InlineData("MapError", "new Other()", true, HandwrittenCall)]
    [InlineData("OrElse", "Ok(1)", false, HandwrittenCall)]
    [InlineData("OrElse", "Ok(1)", true, HandwrittenCall)]
    [InlineData("MapError", "new Other()", false, ImportedCall)]
    [InlineData("MapError", "new Other()", true, ImportedCall)]
    [InlineData("OrElse", "Ok(1)", false, ImportedCall)]
    [InlineData("OrElse", "Ok(1)", true, ImportedCall)]
    [InlineData("MapError", "new Other()", false, WrapperCall)]
    [InlineData("MapError", "new Other()", true, WrapperCall)]
    [InlineData("OrElse", "Ok(1)", false, WrapperCall)]
    [InlineData("OrElse", "Ok(1)", true, WrapperCall)]
    public async Task Compile_Should_PassThroughUnknownErrors_When_TheSourceHasACatchAll(
        string operation,
        string action,
        bool query,
        string source)
    {
        // arrange
        var producer = OpenProducer(source);
        var reference = producer?.EmitReference();
        var missing = producer is null ? "Missing" : "Producer.Missing";
        var incomplete = MakeOpen(
            $"{operation}(error => error switch {{ {missing} => {action} }})",
            query,
            source,
            reference);
        Assert.Equal("FOAM310", Assert.Single(await Diagnostics(incomplete.Run())).Id);
        var handler = $"{operation}(error => error switch {{ {missing} => {action}, _ => error }})";
        var run = MakeOpen(handler, query, source, reference).Run();
        Assert.Empty(await Diagnostics(run));

        var context = new AssemblyLoadContext("Open error switch", isCollectible: true);
        try
        {
            var library = producer is null ? null : Load(context, producer);
            var consumer = Load(context, run);
            var original = library is null
                ? consumer.GetType("Demo.Handwritten", throwOnError: true)!
                : library.GetType("Producer.Opened", throwOnError: true)!;
            var error = original.GetField("Error")!.GetValue(null);
            var type = consumer.GetType("Demo.Read", throwOnError: true)!;
            var step = Assert.IsAssignableFrom<IStep<int>>(Activator.CreateInstance(type));

            // act
            var result = await TestExecutor.ExecuteAsync(
                step,
                cancellationToken: TestContext.Current.CancellationToken);

            // assert
            Assert.False(result.IsOk);
            Assert.Same(error, result.Error.Value);
        }
        finally
        {
            context.Unload();
        }
    }

    [Theory]
    [InlineData("MapError", "new Other()", false)]
    [InlineData("MapError", "new Other()", true)]
    [InlineData("OrElse", "Ok(1)", false)]
    [InlineData("OrElse", "Ok(1)", true)]
    public async Task Analyze_Should_PreferFOAM507_When_AWrapperChildHandlerHasAnIncompleteSwitch(
        string operation,
        string action,
        bool query)
    {
        // arrange
        var expression = $"Child.{operation}(error => error switch {{ Missing => {action} }})";
        if (query)
        {
            expression = $"from value in {expression} select value";
        }

        var test = new CompilationTest(
            Source
                + $$"""

                [Step] public partial record Read(IStep<int> Child)
                {
                    private IStep<int> Execute() => {{expression}};
                }
                """);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal(["FOAM506", "FOAM507"], diagnostics.Select(diagnostic => diagnostic.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_ReportFOAM310_When_TheWrapperHandlerDiagnosticIsSuppressed(bool pragma)
    {
        // arrange
        var test = new CompilationTest(
            Source
                + "\n"
                + (pragma ? "#pragma warning disable FOAM506, FOAM507\n" : "")
                + """
                [Step] public partial record Read(IStep<int> Child)
                {
                    private IStep<int> Execute() => Child.MapError(error => error switch { Missing => new Other() });
                }
                """);
        var options = test.Compilation.Options;
        var suppression = options.SpecificDiagnosticOptions.SetItem("FOAM506", ReportDiagnostic.Suppress);
        test.SetOptions(
            options.WithSpecificDiagnosticOptions(
                pragma ? suppression : suppression.SetItem("FOAM507", ReportDiagnostic.Suppress)));

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var diagnostic = Assert.Single(diagnostics, static issue => !issue.IsSuppressed);
        Assert.Equal("FOAM310", diagnostic.Id);
        Assert.DoesNotContain(
            run.Result.GeneratedSources,
            static source => source.HintName == "Foam.PlanNodes.Demo.Read.0.g.cs");
    }

    [Theory]
    [InlineData("MapError", "new Other()")]
    [InlineData("OrElse", "Ok(1)")]
    public async Task Analyze_Should_ReportOnlyTheNestedSwitch_When_TheOuterSwitchHasACatchAll(
        string operation,
        string action)
    {
        // arrange
        var test = MakeOpen($"{operation}(error => error switch {{ _ => error switch {{ Missing => {action} }} }})");

        // act
        var run = test.Run();
        var diagnostics = await Diagnostics(run);

        // assert
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM310", diagnostic.Id);
        var text = run.Input.SyntaxTrees.Single().GetText(TestContext.Current.CancellationToken).ToString();
        Assert.Equal(text.LastIndexOf("switch", StringComparison.Ordinal), diagnostic.Location.SourceSpan.Start);
    }

    [Theory]
    [InlineData("_", null)]
    [InlineData("(_)", null)]
    [InlineData("var x", null)]
    [InlineData("(var x)", null)]
    [InlineData("object", "CS8655")]
    [InlineData("(object)", "CS8655")]
    [InlineData("object x", null)]
    [InlineData("(object x)", null)]
    [InlineData("{ }", "CS8655")]
    [InlineData("({ })", "CS8655")]
    [InlineData("{ } x", null)]
    [InlineData("({ } x)", null)]
    [InlineData("not null", "CS8655")]
    [InlineData("(not null)", "CS8655")]
    [InlineData("Missing or _", null)]
    [InlineData("Missing or object", "CS8655")]
    [InlineData("Missing or { }", "CS8655")]
    [InlineData("Missing or not null", "CS8655")]
    [InlineData("_ when Check()", "CS8846")]
    [InlineData("_ when true", null)]
    public async Task Analyze_Should_MatchTheAuthoredCSharpExhaustiveness_When_SwitchingOnTheOpenError(
        string pattern,
        string? expected)
    {
        // arrange
        var test = MakeOpen($"MapError(error => error switch {{ {pattern} => new Other() }})");

        // act
        var run = test.Run();
        var tree = run.Input.SyntaxTrees.Single();
        var diagnostics = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic =>
                diagnostic.Location.SourceTree == tree && diagnostic.Severity >= DiagnosticSeverity.Warning
            );

        // assert
        Assert.Equal(expected is null ? [] : new[] { expected }, diagnostics.Select(diagnostic => diagnostic.Id));
        var actual = await Diagnostics(run);
        if (expected == "CS8846")
        {
            Assert.Equal("FOAM310", Assert.Single(actual).Id);
        }
        else
        {
            Assert.DoesNotContain(actual, diagnostic => diagnostic.Id == "FOAM310");
        }
    }

    private const string CommonSwitches = """
        using Foam;
        using static Foam.Flow;
        namespace Q;
        public sealed record E1(int Id);
        public sealed record E2(int Id);
        public sealed record E3(int Id);
        public sealed record Gone(int Id);
        public static class Shared
        {
            public static readonly Gone G = new(9);
        }
        [Step] public partial record Src(int M)
        {
            private Result<int> Execute() => M switch { 1 => Error(new E1(1)), 2 => Error(new E2(2)), 3 => Error(new E3(3)), _ => Ok(M) };
        }
        [Step] public partial record Create(int Id)
        {
            private Result<int> Execute() => Ok(Id);
        }
        """;

    private const string NestedSwitches = """
        using Foam;
        using static Foam.Flow;
        namespace Q;
        // nested error switches in one MapError helper: inner in the discard arm (M3 -> inner unmatched E3), inner in a first arm
        [Step] public partial record ZN1(int M)
        {
            private IStep<int> Execute() => Steps.Src(M).MapError(error =>
                error switch
                {
                    E1 => Shared.G,
                    _ => error
                        switch
                        {
                            E2 => Shared.G, _ when M < 0 => Shared.G,
                        },
                });
        }
        [Step] public partial record ZN2(int M)
        {
            private IStep<int> Execute() => Steps.Src(M).MapError(error =>
                error switch
                {
                    E1 => error
                        switch
                        {
                            E2 => Shared.G, _ when M < 0 => Shared.G,
                        },
                    E2 => Shared.G, _ when M < 0 => Shared.G,
                });
        }
        """;

    private const string SequentialSwitches = """
        using Foam;
        using static Foam.Flow;
        namespace Q;
        // sequential error switches in one MapError helper (ternary on a non-error condition)
        [Step] public partial record ZS1(int M)
        {
            private IStep<int> Execute() => Steps.Src(M).MapError(error => M > 1
                ? error
                    switch
                    {
                        E2 => Shared.G, _ when M < 0 => Shared.G,
                    }
                : error
                    switch
                    {
                        E3 => Shared.G, _ when M < 0 => Shared.G,
                    });
        }
        """;

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public async Task Emit_Should_KeepTheOriginalPayload_When_AHelperMissesAnUntrackedSwitch(
        OptimizationLevel optimization)
    {
        const string source = """
            using Foam;
            using static Foam.Flow;
            namespace Q;
            public sealed record Wrapped(int Value);
            [Step] public partial record UntrackedSwitch(int M)
            {
                private IStep<int> Execute() => Steps.Src(M).MapError(error => M > 2
                    ? new Wrapped(error switch { E1 => 1 })
                    : M > 1
                        ? error switch { E2 => Shared.G, _ when M < 0 => Shared.G }
                        : error switch { E1 => Shared.G, _ when M < 0 => Shared.G });
            }
            """;
        // The nested switch in the copied arm has no index; rethrow maps to the first tracked switch.
        await AssertSwitchLocation(
            source,
            "Untracked.cs",
            "UntrackedSwitch",
            3,
            "E3",
            "Execute_MapError",
            10,
            21,
            optimization);
    }

    [Theory]
    [InlineData("F02.cs", "ZN1", 3, "E3", 12, 17, OptimizationLevel.Debug)]
    [InlineData("F02.cs", "ZN1", 3, "E3", 12, 17, OptimizationLevel.Release)]
    [InlineData("F02.cs", "ZN2", 1, "E1", 24, 17, OptimizationLevel.Debug)]
    [InlineData("F02.cs", "ZN2", 1, "E1", 24, 17, OptimizationLevel.Release)]
    [InlineData("F02.cs", "ZN2", 3, "E3", 21, 15, OptimizationLevel.Release)]
    [InlineData("F03.cs", "ZS1", 1, "E1", 14, 13, OptimizationLevel.Debug)]
    [InlineData("F03.cs", "ZS1", 1, "E1", 14, 13, OptimizationLevel.Release)]
    [InlineData("F03.cs", "ZS1", 3, "E3", 9, 13, OptimizationLevel.Release)]
    public async Task Emit_Should_ShowTheLineOfTheSwitchThatThrew_When_AHandlerHoldsSeveralSwitches(
        string file,
        string step,
        int mode,
        string payload,
        int line,
        int column,
        OptimizationLevel optimization)
    {
        var source = file == "F02.cs" ? NestedSwitches : SequentialSwitches;
        await AssertSwitchLocation(source, file, step, mode, payload, "Execute_MapError", line, column, optimization);
    }

    [Theory]
    [InlineData("MapError", "Shared.G", "Execute_MapError", OptimizationLevel.Debug)]
    [InlineData("MapError", "Shared.G", "Execute_MapError", OptimizationLevel.Release)]
    [InlineData("OrElse", "Ok(1)", "Execute_Switch", OptimizationLevel.Debug)]
    [InlineData("OrElse", "Ok(1)", "Execute_Switch", OptimizationLevel.Release)]
    public async Task Emit_Should_MapOnlyTheKeyword_When_AHelperRethrows(
        string operation,
        string arm,
        string helper,
        OptimizationLevel optimization)
    {
        var source = $$"""
            using Foam;
            using static Foam.Flow;
            namespace Q;
            [Step] public partial record Single(int M)
            {
                private IStep<int> Execute() => Steps.Src(M).{{operation}}(error => error
                    switch
                    {
                        E1 => {{arm}}, _ when M < 0 => {{arm}},
                    });
            }
            """;
        await AssertSwitchLocation(source, "Single.cs", "Single", 3, "E3", helper, 7, 9, optimization);
    }

    [Theory]
    [InlineData("F02.cs", new int[] { 12, 21, 24 }, new int[] { 17, 15, 17 })]
    [InlineData("F03.cs", new int[] { 9, 14 }, new int[] { 13, 13 })]
    public async Task Analyze_Should_ReportOnlyTheCopiedWarning_When_AHandlerHoldsSeveralClosedSwitches(
        string file,
        int[] lines,
        int[] columns)
    {
        var test = new CompilationTest(CommonSwitches);
        test.Add(file == "F02.cs" ? NestedSwitches : SequentialSwitches, file);
        var run = test.Run();

        var actual = await Diagnostics(run);

        Assert.Equal(lines.Length, actual.Length);
        foreach (
            var (diagnostic, index) in actual
                .OrderBy(d => d.Location.GetMappedLineSpan().StartLinePosition)
                .Select((diagnostic, index) => (diagnostic, index)))
        {
            Assert.Equal("CS8846", diagnostic.Id);
            Assert.DoesNotContain("'object'", diagnostic.GetMessage());
            var span = diagnostic.Location.GetMappedLineSpan();
            Assert.True(span.HasMappedPath);
            Assert.Equal(file, span.Path);
            Assert.Equal(new LinePosition(lines[index] - 1, columns[index] - 1), span.StartLinePosition);
        }
    }

    private static async Task AssertSwitchLocation(
        string source,
        string file,
        string step,
        int mode,
        string payload,
        string helper,
        int line,
        int column,
        OptimizationLevel optimization)
    {
        var test = new CompilationTest(CommonSwitches);
        test.Add(source, file);
        var options = test.Compilation.Options;
        test.SetOptions(
            options
                .WithOptimizationLevel(optimization)
                .WithSpecificDiagnosticOptions(
                    options.SpecificDiagnosticOptions.SetItems([
                        new("CS8509", ReportDiagnostic.Suppress),
                        new("CS8846", ReportDiagnostic.Suppress)
                    ])));
        var run = test.Run();
        Assert.Empty(await Diagnostics(run));
        using var pe = new MemoryStream();
        using var pdb = new MemoryStream();
        var output = run.Output;
        foreach (var tree in run.Input.SyntaxTrees)
        {
            output = output.ReplaceSyntaxTree(
                tree,
                tree.WithChangedText(SourceText.From(tree.GetText().ToString(), System.Text.Encoding.UTF8)));
        }
        var emitted = output.Emit(
            pe,
            pdb,
            options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        pe.Position = 0;
        pdb.Position = 0;
        var context = new AssemblyLoadContext("Error switches", isCollectible: true);
        try
        {
            var assembly = context.LoadFromStream(pe, pdb);
            var type = assembly.GetType($"Q.{step}", throwOnError: true)!;
            var assert = typeof(ErrorSwitchTests).GetMethod(
                nameof(AssertExecution),
                BindingFlags.NonPublic | BindingFlags.Static)!;
            pdb.Position = 0;
            using var provider = MetadataReaderProvider.FromPortablePdbStream(pdb);
            await (Task)
                assert
                    .MakeGenericMethod(type)
                    .Invoke(null, [mode, payload, helper, file, line, column, provider.GetMetadataReader()])!;
        }
        finally
        {
            context.Unload();
        }
    }

    private static async Task AssertExecution<TStep>(
        int mode,
        string payload,
        string helper,
        string file,
        int line,
        int column,
        MetadataReader pdb)
        where TStep : IStep<int>
    {
        var step = (TStep)Activator.CreateInstance(typeof(TStep), mode)!;
        var compiled = (Plan<TStep, int>)typeof(TStep).GetProperty("Plan")!.GetValue(null)!;
        var walked = compiled.RewriteWithoutCompiledMethods();
        Assert.True(compiled.Root.HasCompiledMethod);
        Assert.False(walked.Root.HasCompiledMethod);
        var frames = new List<StackFrame>();
        foreach (var plan in new[] { compiled, walked })
        {
            var exception = await Assert.ThrowsAsync<SwitchExpressionException>(async () =>
                await StepRuntime.Default.RunAsync(plan, step, default)
            );
            Assert.Equal(payload, exception.UnmatchedValue!.GetType().Name);
            frames.Add(new StackTrace(exception, fNeedFileInfo: true).GetFrame(0)!);
        }

        Assert.All(
            frames,
            first =>
            {
                var method = first.GetMethod()!;
                Assert.Equal(typeof(TStep), method.DeclaringType);
                Assert.Equal(helper, method.Name);
                Assert.Equal(file, Path.GetFileName(first.GetFileName()));
                Assert.Equal(line, first.GetFileLineNumber());
                Assert.Equal(column, first.GetFileColumnNumber());
                var points = pdb.GetMethodDebugInformation(MetadataTokens.MethodDefinitionHandle(method.MetadataToken))
                    .GetSequencePoints();
                var rethrow = points.Last(point => point.Offset <= first.GetILOffset());
                Assert.False(rethrow.IsHidden);
                Assert.Equal(file, Path.GetFileName(pdb.GetString(pdb.GetDocument(rethrow.Document).Name)));
                Assert.Equal((line, column), (rethrow.StartLine, rethrow.StartColumn));
                Assert.Equal((line, column + "switch".Length), (rethrow.EndLine, rethrow.EndColumn));
            });
    }

    private sealed class AuthoredWarningOptions(
        string id = "CS8509",
        ReportDiagnostic configured = ReportDiagnostic.Suppress) : SyntaxTreeOptionsProvider
    {
        public override GeneratedKind IsGenerated(SyntaxTree tree, CancellationToken cancellationToken)
            => GeneratedKind.Unknown;

        public override bool TryGetDiagnosticValue(
            SyntaxTree tree,
            string diagnosticId,
            CancellationToken cancellationToken,
            out ReportDiagnostic severity)
        {
            severity = configured;
            return tree.FilePath == "Steps.cs" && diagnosticId == id;
        }

        public override bool TryGetGlobalDiagnosticValue(
            string diagnosticId,
            CancellationToken cancellationToken,
            out ReportDiagnostic severity)
        {
            severity = ReportDiagnostic.Default;
            return false;
        }
    }

    private const string ImportedOpenProducer = """
        using System.Threading.Tasks;
        using Foam;

        namespace Producer;

        public sealed record Missing;
        public sealed record Denied;

        [StepContract(HasOpenErrors = true)]
        public sealed record Opened : IStep<int>
        {
            public static readonly Denied Error = new();

            private static readonly Plan<Opened, int> s_plan = new(
                PlanNode.LeafAsync<Opened, int>(
                    static (ref step, context) => step.Execute(context),
                    CallContract.Empty,
                    []));

            IPlan<int> IStep<int>.Plan => s_plan;

            private ValueTask<Result<int>> Execute(StepContext context) => new(Flow.Error(Error));
        }

        public static class Steps
        {
            [StepFactory]
            public static Opened Opened() => new();
        }
        """;

    private static RunResult? OpenProducer(string source)
        => source == ImportedCall ? new CompilationTest(ImportedOpenProducer, "Producer").Run() : null;

    private static Assembly Load(AssemblyLoadContext context, RunResult run)
    {
        using var stream = new MemoryStream();
        var emit = run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        stream.Position = 0;
        return context.LoadFromStream(stream);
    }

    private static CompilationTest MakeOpen(
        string handler,
        bool query = false,
        string source = HandwrittenCall,
        MetadataReference? reference = null)
    {
        var expression = $"{source}.{handler}";
        if (query)
        {
            expression = $"from value in {expression} select value";
        }

        var steps = $$"""

            public sealed class Handwritten : IStep<int>
            {
                public static readonly Denied Error = new();

                private static readonly Plan<Handwritten, int> s_plan = new(
                    PlanNode.LeafAsync<Handwritten, int>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;

                private System.Threading.Tasks.ValueTask<Result<int>> Execute(StepContext context) => new(Error(Error));
            }
            [Step] public partial record PassThrough(IStep<int> Child)
            {
                private IStep<int> Execute() => Child;
            }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => {{expression}};
                private static bool Check() => true;
            }
            """;
        return new(Source + steps, reference: reference);
    }

    private static CompilationTest Make(string handler, string directive = "")
        => new(
            Source
                + $$"""

                {{directive}}
                [Step] public partial record Read(int Id)
                {
                    private IStep<int> Execute() => Steps.Load(Id).{{handler}};
                }
                """);

    private static async Task<Diagnostic[]> Diagnostics(RunResult run)
    {
        var diagnostics = await run
            .Output.WithAnalyzers(
                FoamAnalyzerSet.All,
                new CompilationWithAnalyzersOptions(
                    new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty),
                    null,
                    true,
                    false,
                    true))
            .GetAllDiagnosticsAsync(TestContext.Current.CancellationToken);
        return run
            .GeneratorDiagnostics.Concat(diagnostics)
            .Where(d => d.Severity >= DiagnosticSeverity.Warning && !d.IsSuppressed)
            .ToArray();
    }
}
