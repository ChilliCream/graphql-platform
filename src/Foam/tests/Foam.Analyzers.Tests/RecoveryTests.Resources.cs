using System.Reflection;
using System.Runtime.Loader;

namespace Foam.Analyzers.Tests;

public partial class RecoveryTests
{
    [Fact]
    public async Task Generate_Should_RequireMochaResources_When_FallbacksCanRun()
    {
        // arrange
        const string source = """
            using Foam;
            using Mocha.Mediator;
            using static Foam.Flow;

            namespace App;

            public record Lease;
            public record Missing;

            [Step] public sealed partial record ReadLease
            {
                private Result<int> Execute([Scoped] Lease lease) => Ok(100);
            }

            [Step] public sealed partial record Always
            {
                private Result<int> Execute() => Ok(42);
            }

            [Step] public sealed partial record Fallible(int Id)
            {
                private Result<int> Execute() => Id == 0 ? Error(new Missing()) : Ok(42);
            }

            [Step] public sealed partial record Plain
            {
                private IStep<int> Execute() => new Always().OrElse(new ReadLease());
            }

            [Step] public sealed partial record Direct : IQuery<int>
            {
                private IStep<int> Execute() => new Always().OrElse(new ReadLease());
            }

            [Step] public sealed partial record Indirect : IQuery<int>
            {
                private IStep<int> Execute() => new Plain();
            }

            [Step] public sealed partial record DeadNested : IQuery<int>
            {
                private IStep<int> Execute() => new Always().OrElse(new Always().OrElse(new ReadLease()).Then(_ => new ReadLease()));
            }

            [Step] public sealed partial record DeadFluent : IQuery<int>
            {
                private IStep<int> Execute() => new Always().OrElse(new ReadLease());
            }

            [Step] public sealed partial record ReachableChain(int Id) : IQuery<int>
            {
                private IStep<int> Execute()
                    => new Always().OrElse(new ReadLease()).Then(_ => new Fallible(Id).OrElse(new ReadLease()));
            }

            [Step] public sealed partial record Reachable(int Id) : IQuery<int>
            {
                private IStep<int> Execute() => new Fallible(Id).OrElse(new ReadLease());
            }
            """;
        var test = new CompilationTest(source, withMocha: true);
        var context = new AssemblyLoadContext(nameof(RecoveryTests), isCollectible: true);

        try
        {
            // act
            var run = test.Run();
            var diagnostics = await run.AnalyzeAsync();
            var assembly = LoadAssembly(context, run);
            var stepNames = new[] { "Plain", "Direct", "Indirect", "DeadNested", "DeadFluent" };
            var outcomes = new List<(bool IsOk, int Value, int ResourceCount)>();
            foreach (var name in stepNames)
            {
                var type = assembly.GetType($"App.{name}", throwOnError: true)!;
                var contract = type.GetCustomAttribute<StepContractAttribute>()!;
                var result = await RunStepAsync(type);
                outcomes.Add((result.IsOk, result.Value, contract.Resources.Length));
            }

            // assert
            Assert.Equal(
                [
                    ("FOAM309", UnreachableFallback("new Always()"), "new Always().OrElse(new ReadLease())"),
                    ("FOAM309", UnreachableFallback("new Always()"), "new Always().OrElse(new ReadLease())"),
                    (
                        "FOAM309",
                        UnreachableFallback("new Always()"),
                        "new Always().OrElse(new Always().OrElse(new ReadLease()).Then(_ => new ReadLease()))"),
                    ("FOAM309", UnreachableFallback("new Always()"), "new Always().OrElse(new ReadLease())"),
                    ("FOAM309", UnreachableFallback("new Always()"), "new Always().OrElse(new ReadLease())"),
                    (
                        "FOAM304",
                        BroadFallback(
                            "ReachableChain",
                            "new Fallible(Id)",
                            "new ReadLease()",
                            "App.Missing",
                            "new Fallible(Id).OrElse(error => error switch { global::App.Missing => new ReadLease(), _ => error })"),
                        "new Fallible(Id).OrElse(new ReadLease())"),
                    (
                        "FOAM502",
                        DiagnosticMessages.MissingLease("new ReadLease()", "ReachableChain", "App"),
                        "new ReadLease()"),
                    (
                        "FOAM304",
                        BroadFallback(
                            "Reachable",
                            "new Fallible(Id)",
                            "new ReadLease()",
                            "App.Missing",
                            "new Fallible(Id).OrElse(error => error switch { global::App.Missing => new ReadLease(), _ => error })"),
                        "new Fallible(Id).OrElse(new ReadLease())"),
                    (
                        "FOAM502",
                        DiagnosticMessages.MissingLease("new ReadLease()", "Reachable", "App"),
                        "new ReadLease()")
                ],
                DescribeIssues(run, diagnostics));
            Assert.Equal(Enumerable.Repeat((true, 42, 0), stepNames.Length), outcomes);
        }
        finally
        {
            context.Unload();
        }
    }
}
