using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public partial class RecoveryTests
{
    [Theory]
    [InlineData(
        "new S.LoadOther().OrElse(failure => failure switch { Other => (Result<int>)Error<__Error__>(new __Error__()), _ => failure })",
        "Error<Error>(new Error())",
        "App.Error")]
    [InlineData(
        "new S.LoadOther().OrElse(failure => failure switch { Other => (Result<int>)Error((__Error__)new __Error__()), _ => failure })",
        "Error((Error)new Error())",
        "App.Error")]
    [InlineData(
        "new S.LoadOther().OrElse(failure => failure switch { Other => (Result<int>)Error(new __Error__()), _ => failure })",
        "Error(new Error())",
        "App.Error")]
    [InlineData(
        "new LoadError().OrElse(failure => failure switch { __Error__ => (Result<int>)Error(new Other()), _ => failure })",
        "Error",
        "App.Other")]
    [InlineData(
        "new LoadError().MapError(failure => failure switch { __Error__ => new Other(), _ => failure })",
        "Error",
        "App.Other")]
    [InlineData(
        "new LoadError().OrElse(failure => failure switch { __Error__ => S.LoadOther(), _ => failure })",
        "Error",
        "App.Other")]
    [InlineData(
        "new S.LoadOther().OrElse(failure => failure switch { Other => (Result<int>)Error(new Other()), _ => failure })",
        null,
        "App.Other")]
    [InlineData(
        "new S.LoadOther().OrElse(failure => failure switch { Other => (Result<int>)Error<Other>(new Derived()), _ => failure })",
        null,
        "App.Other")]
    public async Task Generate_Should_CheckFinalErrorBindings_When_AGeneratedUnionCanShadowAnAuthoredType(
        string expression,
        string? affectedSite,
        string error)
    {
        // arrange
        var source = $$"""
            using Foam;
            using static Foam.Flow;
            namespace App;

            public record Error;
            public record Other;
            public record Derived : Other;

            public static partial class S
            {
                [Step] public sealed partial record LoadOther
                {
                    private Result<int> Execute() => Error(new Other());
                }
            }

            [Step] public sealed partial record LoadError
            {
                private Result<int> Execute() => Error(new global::App.Error());
            }

            [Step] public sealed partial record Recovered
            {
                private IStep<int> Execute() => {{expression}};
            }
            """;
        var qualified = source.Replace("__Error__", "global::App.Error", StringComparison.Ordinal);
        var shadowed = source.Replace("__Error__", "Error", StringComparison.Ordinal);
        var test = new CompilationTest(qualified);

        // act
        var before = test.Run();
        test.Replace("Steps.cs", shadowed);
        var changed = test.Run();
        var fresh = test.RunFresh();
        test.Replace("Steps.cs", qualified);
        var repaired = test.Run();
        var diagnostics = await changed.AnalyzeAsync();
        var context = new AssemblyLoadContext(nameof(RecoveryTests), isCollectible: true);

        try
        {
            var step = LoadAssembly(context, repaired).GetType("App.Recovered", throwOnError: true)!;
            var outcome = await RunStepAsync(step);
            var contract = step.GetCustomAttribute<StepContractAttribute>()!;

            // assert
            var mismatches = AssertHiddenErrors(changed, diagnostics, expression.Split("__Error__").Length - 1);
            if (affectedSite == "Error")
            {
                Assert.Empty(mismatches);
                Assert.Equal(affectedSite, RejectedRecoveryPattern(changed));
                Assert.Equal(affectedSite, RejectedRecoveryPattern(fresh));
            }
            else
            {
                Assert.Equal(affectedSite is null ? [] : [("FOAM302", affectedSite)], ErrorTypeSites(changed, mismatches));
                Assert.Empty(CompilerIssues(changed));
            }
            Assert.Equal(DescribeIssues(changed, diagnostics), DescribeIssues(fresh, await fresh.AnalyzeAsync()));
            const string hint = "Foam.Root.App.Recovered";
            Assert.Equal((fresh.GetSource(hint), before.GetSource(hint)),
                (changed.GetSource(hint), repaired.GetSource(hint)));
            Assert.Empty((await before.AnalyzeAsync()).Concat(await repaired.AnalyzeAsync()));
            Assert.Equal((error, error), (outcome.Error.Type.FullName, contract.Errors.Single().FullName));
        }
        finally
        {
            context.Unload();
        }
    }

    [Theory]
    [InlineData("Error", "Error", "Error", "Error(Mark(new Error()))")]
    [InlineData("Error", "global::App.Error", "Error", null)]
    [InlineData("global::App.Error", "Error", null, "Error(Mark(new Error()))")]
    [InlineData("global::App.Error", "global::App.Error", null, null)]
    public async Task Generate_Should_CheckBothRecoveryBindings_When_TheDeclaredErrorSetStaysTheSame(
        string selector,
        string replacement,
        string? selectorSite,
        string? replacementSite)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using static Foam.Flow;
            namespace App;

            public record Error;

            [Step] public sealed partial record Load
            {
                private Result<int> Execute() => Error(new global::App.Error());
            }

            [Step] public sealed partial record Recovered
            {
                public int Calls { get; private set; }

                private T Mark<T>(T value)
                {
                    Calls++;
                    return value;
                }

                private IStep<int> Execute()
                    => new Load().OrElse(failure => failure switch { {{selector}} => (Result<int>)Error(Mark(new {{replacement}}())), _ => failure });
            }
            """);
        (string Id, string Source)[] expected = replacementSite is null ? [] : [("FOAM302", replacementSite)];
        var context = new AssemblyLoadContext(nameof(RecoveryTests), isCollectible: true);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        try
        {
            // assert
            var hidden = new[] { selector, replacement }.Count(static name => name == "Error");
            Assert.Equal(expected, ErrorTypeSites(run, AssertHiddenErrors(run, diagnostics, hidden)));
            Assert.Equal("App.Error", Assert.Single(DeclaredRecoveryErrors(run, "App.Recovered")).ToDisplayString());
            if (selectorSite is not null)
            {
                Assert.Equal(selectorSite, RejectedRecoveryPattern(run));
                return;
            }
            if (replacementSite is not null)
            {
                Assert.Empty(CompilerIssues(run));
                return;
            }

            var step = LoadAssembly(context, run).GetType("App.Recovered", throwOnError: true)!;
            var instance = (IStep<int>)Activator.CreateInstance(step)!;
            var outcome = await TestExecutor.ExecuteAsync(
                instance,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal("App.Error", outcome.Error.Type.FullName);
            Assert.Equal(1, step.GetProperty("Calls")!.GetValue(instance));
        }
        finally
        {
            context.Unload();
        }
    }

    // FOAM107 names each hidden use. The other diagnostics are returned.
    private static Diagnostic[] AssertHiddenErrors(RunResult run, Diagnostic[] diagnostics, int count)
    {
        var hidden = diagnostics.Where(static issue => issue.Id == "FOAM107").ToArray();
        Assert.Equal(count, hidden.Length);
        Assert.All(DescribeIssues(run, hidden), static issue => Assert.Equal("Error", issue.Source));
        return diagnostics.Except(hidden).ToArray();
    }
}
