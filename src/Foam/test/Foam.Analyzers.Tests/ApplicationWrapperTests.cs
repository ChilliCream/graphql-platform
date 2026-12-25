using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using CookieCrumble;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public class ApplicationWrapperTests
{
    private const string ReadWithLease = """
        using System.Collections.Generic;
        using Foam;
        using LeaseLibrary;

        namespace Application;

        [Step]
        public sealed partial record ReadReport(List<string> Calls, bool IsUnavailable, bool IsMissing)
        {
            private IStep<int> Execute() => Steps.ReadLease(IsMissing).WithLease(Calls, IsUnavailable);
        }
        """;

    private const string ReadWithRepetition = """
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Foam;

        namespace Application;

        [Step]
        public sealed partial record ReadReport(List<string> Calls, Task Ready, int BusyReads, bool IsMissing)
        {
            private IStep<int> Execute()
                => ReadingLibrary.Steps.TryAgain<int, ReadBusy>(
                    Steps.PrepareRead(Calls).Then(Steps.ReadValue(Calls, Ready, BusyReads, IsMissing)));
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_ReleaseLease_When_ApplicationStepUsesScopedWrapper(bool isImported)
    {
        // arrange
        var library = new CompilationTest("namespace LeaseLibrary;", "LeaseLibrary");
        library.AddScope();
        var producer = isImported ? library.Run() : null;
        var test = new CompilationTest(ReadWithLease, reference: producer?.EmitReference(metadataOnly: true));
        if (!isImported)
        {
            test.AddScope();
        }
        test.AddScopedRead();

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        var producerDiagnostics = producer is null ? [] : await producer.AnalyzeAsync();
        var context = new AssemblyLoadContext("ApplicationScope", isCollectible: true);
        try
        {
            var type = LoadReport(context, run, producer);
            var successful = await ReadReportAsync(type, isUnavailable: false, isMissing: false);
            var unavailable = await ReadReportAsync(type, isUnavailable: true, isMissing: false);
            var missing = await ReadReportAsync(type, isUnavailable: false, isMissing: true);

            // assert
            Assert.Empty(producerDiagnostics.Concat(diagnostics));
            Assert.Empty(type.GetCustomAttribute<StepContractAttribute>()!.Resources);
            Assert.Equal(["Application.ReadingMissing", "LeaseLibrary.LeaseUnavailable"], GetErrors(type));
            Assert.Equal(("42", "open, read, release"), successful);
            Assert.Equal(
                (("LeaseUnavailable", "open"), ("ReadingMissing", "open, read, release")),
                (unavailable, missing));
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public async Task Link_Should_RejectScopedRead_When_ApplicationStepOmitsWrapper()
    {
        // arrange
        var library = new CompilationTest("namespace LeaseLibrary;", "LeaseLibrary");
        library.AddScope();
        var producer = library.Run();
        var test = new CompilationTest("""
            using Foam;
            using Mocha.Mediator;

            namespace Application;

            [Step]
            public sealed partial record ReadReport : IQuery<ReadReport.Result>
            {
                private IStep<int> Execute() => Steps.ReadLease(false);
            }
            """, reference: producer.EmitReference(metadataOnly: true), withMocha: true);
        test.AddScopedRead();

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        AssertDiagnostics(diagnostics,
            ("FOAM502", DiagnosticMessages.MissingLease("Steps.ReadLease(false)", "ReadReport", "LeaseLibrary")));
        await run.GetSnapshot(reference: producer, diagnostics: diagnostics)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_RejectWrapper_When_SuccessRequiresTwoChildVisits()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;

            namespace ReadingLibrary;

            [Step]
            public sealed partial record ReadTwice<T>(IStep<T> Work)
            {
                private IStep<T> Execute() => Work.Then(Work);
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        AssertDiagnostics(diagnostics,
            ("FOAM506", "Wrapper 'ReadTwice' does not run child 'Work' exactly once on every successful path. "
                + "Run the original child 'Work' once on each successful path. Do not replace the child with a synthetic Ok."
                + " See https://chillicream.com/docs/foam/diagnostics/foam506 or docs/diagnostics/FOAM506.md in the Foam package."));
        await run.GetSnapshot(diagnostics: diagnostics).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_RejectManualWrapper_When_DeclaredInSameCompilation()
    {
        // arrange
        var test = new CompilationTest(ReadWithRepetition);
        test.AddManualWrapper();
        test.AddReadingPlan();

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Equal(["FOAM201", "FOAM206"], diagnostics.Select(static issue => issue.Id));
        Assert.All(diagnostics, static issue => Assert.Contains("TryAgain<int, ReadBusy>", issue.GetMessage(), StringComparison.Ordinal));
        await run.GetSnapshot(diagnostics: diagnostics).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(false, 0, false, "42")]
    [InlineData(false, 0, true, "ReadingMissing")]
    [InlineData(false, 1, false, "42")]
    [InlineData(true, 1, false, "42")]
    [InlineData(true, 1, true, "ReadingMissing")]
    [InlineData(true, 2, false, "ReadBusy")]
    public async Task RunAsync_Should_KeepChildOutcome_When_ImportedWrapperRepeatsPrebuiltPlan(
        bool suspends,
        int busyReads,
        bool isMissing,
        string expectedOutcome)
    {
        // arrange
        var library = new CompilationTest("namespace ReadingLibrary;", "ReadingLibrary");
        library.AddManualWrapper();
        var producer = library.Run();
        var test = new CompilationTest(ReadWithRepetition, reference: producer.EmitReference(metadataOnly: true));
        test.AddReadingPlan();
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        var producerDiagnostics = await producer.AnalyzeAsync();
        var context = new AssemblyLoadContext("ApplicationRepetition", isCollectible: true);
        try
        {
            var type = LoadReport(context, run, producer);
            var calls = new List<string>();
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var step = CreateReport(type, calls, suspends ? ready.Task : Task.CompletedTask, busyReads, isMissing);
            var cancellationToken = TestContext.Current.CancellationToken;

            // act
            var pending = TestExecutor.ExecuteAsync(step, cancellationToken: cancellationToken);
            var completed = pending.IsCompleted;
            ready.SetResult();
            var result = await pending;

            // assert
            Assert.Empty(producerDiagnostics.Concat(diagnostics));
            Assert.Equal(["Application.ReadBusy", "Application.ReadingMissing"], GetErrors(type));
            Assert.Equal(!suspends, completed);
            Assert.Equal(expectedOutcome, GetOutcome(result));
            Assert.Equal(busyReads == 0 ? ["prepare", "read 1"]
                : new[] { "prepare", "read 1", "prepare", "read 2" }, calls);
        }
        finally
        {
            context.Unload();
        }
    }

    private static void AssertDiagnostics(Diagnostic[] diagnostics, params (string Id, string Message)[] expected)
        => Assert.Equal(expected, diagnostics.Select(d => (d.Id, d.GetMessage(CultureInfo.InvariantCulture))));

    private static Type LoadReport(AssemblyLoadContext context, RunResult consumer, RunResult? producer)
    {
        if (producer is not null)
        {
            Load(context, producer);
        }
        return Load(context, consumer).GetType("Application.ReadReport", throwOnError: true)!;
    }

    private static Assembly Load(AssemblyLoadContext context, RunResult run)
    {
        using var stream = new MemoryStream();
        var emit = run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(emit.Diagnostics.Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        stream.Position = 0;
        return context.LoadFromStream(stream);
    }

    private static IStep<int> CreateReport(Type type, params object[] arguments)
        => (IStep<int>)Activator.CreateInstance(type, arguments)!;

    private static string[] GetErrors(Type type)
        => type.GetCustomAttribute<StepContractAttribute>()!.Errors.Select(error => error.FullName!).ToArray();

    private static async Task<(string Outcome, string Calls)> ReadReportAsync(
        Type type,
        bool isUnavailable,
        bool isMissing)
    {
        var calls = new List<string>();
        var step = CreateReport(type, calls, isUnavailable, isMissing);
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);
        return (GetOutcome(result), string.Join(", ", calls));
    }

    private static string GetOutcome(Result<int> result)
        => result.IsOk ? result.Value.ToString(CultureInfo.InvariantCulture) : result.Error.Type.Name;
}
