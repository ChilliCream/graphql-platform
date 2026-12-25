using System.Reflection;
using System.Runtime.Loader;
using CookieCrumble;

namespace Foam.Analyzers.Tests;

public partial class RecoveryTests
{
    [Theory]
    [InlineData(
        ".OrElse(failure => failure switch { Missing => (Result<int>)Flow.Error(Make(new Token())), _ => failure })",
        "Flow.Error(Make(new Token()))")]
    [InlineData(
        ".OrElse(failure => failure switch { Missing => (Result<int>)Error(Make(new Token())), _ => failure })",
        "Error(Make(new Token()))")]
    [InlineData(".MapError(failure => failure switch { Missing => Stable(new Token()), _ => failure })", null)]
    [InlineData(
        ".OrElse(failure => failure switch { Missing => (Result<int>)Error(Stable(new Token())), _ => failure })",
        null)]
    [InlineData(
        ".MapError(failure => failure switch { Missing => (Old)(Make((object)new Token())), _ => failure })",
        null)]
    [InlineData(
        ".OrElse(failure => failure switch { Missing => (Result<int>)Error<Old>(Make((object)new Token())), _ => failure })",
        null)]
    [InlineData(".MapError(failure => failure switch { Missing => Make((object)new Token()), _ => failure })", null)]
    [InlineData(
        ".OrElse(failure => failure switch { Missing => (Result<int>)Error(Make((object)new Token())), _ => failure })",
        null)]
    [InlineData(".MapError(failure => failure switch { Missing => Make(0), _ => failure })", null)]
    public async Task Generate_Should_RefreshInferredErrorTags_When_AnOverloadCanRebindAfterGeneration(
        string translation,
        string? affectedSite)
    {
        // arrange
        const string token = """
            using Foam;
            using static Foam.Flow;
            namespace App;

            public sealed partial record Token
            {
                private Result<int> Execute() => Ok(0);
            }
            """;
        var marked = token.Replace("public sealed", "[Step] public sealed", StringComparison.Ordinal);
        var test = new CompilationTest($$"""
            using Foam;
            using static Foam.Flow;
            namespace App;

            public record Missing;
            public record Old;
            public record Actual;

            [Step] public sealed partial record Load
            {
                private Result<int> Execute() => Error(new Missing());
            }

            [Step] public sealed partial record Translated
            {
                private static Old Make(object input) => new();
                private static Actual Make(IStep<int> input) => new();
                private static Old Stable(object input) => new();

                private IStep<int> Execute() => new Load(){{translation}};
            }
            """);
        test.Add(token, "Token.cs");

        // act
        var before = test.Run();
        test.Replace("Token.cs", marked);
        var changed = test.Run();
        var clean = test.RunFresh();
        test.Replace("Token.cs", token);
        var repaired = test.Run();
        var diagnostics = await changed.AnalyzeAsync();

        // assert
        Assert.Empty((await before.AnalyzeAsync()).Concat(await repaired.AnalyzeAsync()));
        Assert.Equal(affectedSite is null ? [] : [("FOAM302", affectedSite)], ErrorTypeSites(changed, diagnostics));
        Assert.Equal(DescribeIssues(clean, await clean.AnalyzeAsync()), DescribeIssues(changed, diagnostics));
        Assert.Equal(clean.GetSource("Foam.Root.App.Translated"), changed.GetSource("Foam.Root.App.Translated"));
        var actual = affectedSite is null ? ("Old", "Old") : ("Actual", "Old");
        Assert.Equal(new[] { ("Old", "Old"), actual, ("Old", "Old") },
            new[]
            {
                await ReadTranslatedErrorAsync(before, "Translated"),
                await ReadTranslatedErrorAsync(changed, "Translated"),
                await ReadTranslatedErrorAsync(repaired, "Translated")
            });

        if (affectedSite == "Flow.Error(Make(new Token()))")
        {
            await changed
                .GetSnapshot(previous: before, diagnostics: diagnostics)
                .MatchMarkdownAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Generate_Should_ReportTheMapErrorArm_When_ItsOverloadRebinds()
    {
        var run = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            namespace App;

            public record Missing;
            public record Old;
            public record Actual;
            [Step] public sealed partial record Token { private int Execute() => 0; }
            [Step] public sealed partial record Load { private Result<int> Execute() => Error(new Missing()); }
            [Step] public sealed partial record Translated
            {
                private static Old Make(object input) => new();
                private static Actual Make(IStep<int> input) => new();

                private IStep<int> Execute()
                    => new Load().MapError(error => error switch { Missing => Make(new Token()), _ => error });
            }
            """).Run();

        var diagnostics = await run.AnalyzeAsync();

        Assert.Equal([("FOAM302", "Make(new Token())")], ErrorTypeSites(run, diagnostics));
    }

    [Theory]
    [InlineData("Build(new Token()).Error", "Build((object)new Token()).Error")]
    [InlineData("Build(new Token()).Unwrap()", "Build((object)new Token()).Unwrap()")]
    [InlineData("new Token().AsError()", "((object)new Token()).AsError()")]
    [InlineData("new[] { Make(new Token()) }[0]", "new[] { Make((object)new Token()) }[0]")]
    public async Task Generate_Should_CheckTranslatedErrorTags_When_AReceiverCanRebind(
        string provisional,
        string stable)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using static App.Translate;
            using static Foam.Flow;
            namespace App;

            public record Missing;
            public record Old;
            public record Actual;

            public record Wrapped<T>(T Error)
            {
                public T Unwrap() => Error;
            }

            public static class Translate
            {
                public static Wrapped<Old> Build(object source) => new(Make(source));
                public static Wrapped<Actual> Build(IStep<int> source) => new(Make(source));
                public static Old Make(object source) => new();
                public static Actual Make(IStep<int> source) => new();
                public static Old AsError(this object source) => Make(source);
                public static Actual AsError(this IStep<int> source) => Make(source);
            }

            [Step] public sealed partial record Token
            {
                private Result<int> Execute() => Ok(0);
            }

            [Step] public sealed partial record Load
            {
                private Result<int> Execute() => Error(new Missing());
            }

            [Step] public sealed partial record Qualified
            {
                private IStep<int> Execute() => new Load().OrElse(failure => failure switch { Missing => (Result<int>)Flow.Error({{provisional}}), _ => failure });
            }

            [Step] public sealed partial record Failed
            {
                private IStep<int> Execute() => new Load().OrElse(failure => failure switch { Missing => (Result<int>)Error({{provisional}}), _ => failure });
            }

            [Step] public sealed partial record Stable
            {
                private IStep<int> Execute() => new Load().MapError(failure => failure switch { Missing => {{stable}}, _ => failure });
            }

            [Step] public sealed partial record Declared
            {
                private IStep<int> Execute() => new Load().OrElse(failure => failure switch { Missing => (Result<int>)Error<Actual>({{provisional}}), _ => failure });
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        var cases = new[] { "Qualified", "Failed", "Stable", "Declared" };
        var errors = new List<(string Runtime, string Contract)>();
        foreach (var name in cases)
        {
            errors.Add(await ReadTranslatedErrorAsync(run, name));
        }

        // assert
        Assert.Equal(
            [("FOAM302", $"Flow.Error({provisional})"), ("FOAM302", $"Error({provisional})")],
            ErrorTypeSites(run, diagnostics));
        Assert.Equal([("Actual", "Old"), ("Actual", "Old"), ("Old", "Old"), ("Actual", "Actual")], errors);
    }

    [Fact]
    public async Task Generate_Should_CheckEachInferredTag_When_TheContractUnionIsUnchanged()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using static App.Errors;
            using static Foam.Flow;
            namespace App;

            public record Missing;
            public record Old;
            public record Actual;
            public record Derived : Old;

            public static class Errors
            {
                public static Old Left(object input) => new();
                public static Actual Left(IStep<int> input) => new();
                public static Actual Right(object input) => new();
                public static Old Right(IStep<int> input) => new();
            }

            [Step] public sealed partial record Token
            {
                private Result<int> Execute() => Ok(0);
            }

            [Step] public sealed partial record Load
            {
                private Result<int> Execute() => Error(new Missing());
            }

            [Step] public sealed partial record Swapped(bool ChooseLeft)
            {
                private IStep<int> Execute() => ChooseLeft
                    ? new Load().OrElse(failure => failure switch { Missing => (Result<int>)Error(Left(new Token())), _ => failure })
                    : new Load().OrElse(failure => failure switch { Missing => (Result<int>)Error(Right(new Token())), _ => failure });
            }

            [Step] public sealed partial record Handled
            {
                private IStep<int> Execute() => new Load().OrElse(failure => failure switch { Missing => (Result<int>)Error(Left(new Token())), _ => failure })
                    .OrElse(failure => failure switch { Old => Ok(42), _ => failure });
            }

            [Step] public sealed partial record Declared
            {
                private IStep<int> Execute() => new Load().MapError(failure => failure switch { Missing => (Old)(new Derived()), _ => failure })
                    .OrElse(failure => failure switch { Old => (Result<int>)Error<Old>(new Derived()), _ => failure });
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        var declared = await ReadTranslatedErrorAsync(run, "Declared");

        // assert
        Assert.Equal(
            [
                ("FOAM302", "Error(Left(new Token()))"),
                ("FOAM302", "Error(Right(new Token()))"),
                ("FOAM302", "Error(Left(new Token()))")
            ],
            ErrorTypeSites(run, diagnostics));
        Assert.Equal(["Actual", "Old"], ContractTypes(run, "Swapped", 0));
        Assert.Empty(ContractTypes(run, "Handled", 0));
        Assert.Equal(("Old", "Old"), declared);
    }

    private static async Task<(string Runtime, string Contract)> ReadTranslatedErrorAsync(RunResult run, string name)
    {
        var context = new AssemblyLoadContext(nameof(RecoveryTests), isCollectible: true);
        try
        {
            var step = LoadAssembly(context, run).GetType($"App.{name}", throwOnError: true)!;
            var outcome = await RunStepAsync(step);
            return (outcome.Error.Type.Name, step.GetCustomAttribute<StepContractAttribute>()!.Errors.Single().Name);
        }
        finally
        {
            context.Unload();
        }
    }
}
