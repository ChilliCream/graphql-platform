using static Foam.Flow;

namespace Foam.Tests;

public sealed class RuntimeDiagnosticTests
{
    private const string Secret = "sensitive-input-9df17";

    [Fact]
    public void Value_Should_ReportAnUnsitedDiagnostic_When_TheResultFailed()
    {
        // arrange
        Result<int> result = Error(Secret);

        // act
        var error = Assert.Throws<InvalidOperationException>(() => result.Value);

        // assert
        AssertDiagnostic(error, "FOAM902");
        Assert.Contains("Check 'IsOk'", error.Message);
        AssertUnsited(error);
    }

    [Fact]
    public void Failure_Should_ReportAnUnsitedDiagnostic_When_TheResultSucceeded()
    {
        // arrange
        var result = Ok(Secret);

        // act
        var error = Assert.Throws<InvalidOperationException>(() => result.Error);

        // assert
        AssertDiagnostic(error, "FOAM903");
        AssertUnsited(error);
    }

    [Fact]
    public async Task IsOk_Should_ReportAnUnsitedDiagnostic_When_ARootLeafReturnsDefault()
    {
        // arrange
        var leaf =
            PlanNode.LeafAsync<DefaultLeaf, int>(
                static (ref _, _) => new(default(Result<int>)),
                new(),
                [],
                location: new("Workflow.cs", 12, 7));
        var root = new DefaultLeaf();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            _ = (await PlanNode.RunAsync(leaf, root)).IsOk
        );

        // assert
        AssertDiagnostic(error, "FOAM901");
        AssertUnsited(error);
    }

    [Theory]
    [InlineData("FOAM904")]
    [InlineData("FOAM905")]
    public void Get_Should_ReportAnUnsitedDiagnostic_When_AHandwrittenLookupMisses(string code)
    {
        // arrange
        StepContext context = default;

        // act
        var error =
            Assert.Throws<InvalidOperationException>(() =>
                code == "FOAM904" ? context.Get<int>() : context.GetScoped<int>()
            );

        // assert
        AssertDiagnostic(error, code);
        AssertUnsited(error);
    }

    [Fact]
    public void Get_Should_PrintTheAuthoredTypeName_When_AFileLocalServiceIsMissing()
    {
        // arrange
        StepContext context = default;

        // act
        var error = Assert.Throws<InvalidOperationException>(() => context.Get<FileLocalService<string>[]>());

        // assert
        AssertDiagnostic(error, "FOAM904");
        Assert.Contains("Foam.Tests.FileLocalService<string>[]", error.Message);
        Assert.DoesNotContain("__FileLocalService", error.Message);
    }

    [Theory]
    [InlineData("FOAM904", 21, "ServiceDiagnosticStep")]
    [InlineData("FOAM905", 31, "ScopeDiagnosticStep")]
    public async Task RunAsync_Should_ReportTheDeclarationSite_When_AGeneratedLookupMisses(
        string code,
        int line,
        string step)
    {
        // arrange
        IStep<int> leaf = code == "FOAM904" ? new ServiceDiagnosticStep() : new ScopeDiagnosticStep();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await TestExecutor.ExecuteAsync(leaf, cancellationToken: TestContext.Current.CancellationToken)
        );

        // assert
        AssertDiagnostic(error, code);
        AssertSite(error, $"Foam.Tests.{step}", $"DiagnosticSteps.cs({line},17)");
    }

    [Theory]
    [InlineData("success")]
    [InlineData("failure")]
    public async Task Run_Should_ReportTheCleanupSite_When_ReleaseReturnsFailure(string bodyOutcome)
    {
        // arrange
        var bodyFailure = Error(Secret);
        PlanNode<Unit, int> body =
            bodyOutcome == "success" ? PlanNode.Ok<Unit, int>(1) : PlanNode.Fail<Unit, int>((ref _, _) => bodyFailure);
        var release =
            PlanNode.CallAsync<Unit, ReleaseStep, Unit>(
                static (ref _, _) => new(),
                location: new("Workflow.cs", 21, 7));
        var plan = PlanNode.Finally(body, release, new("Workflow.cs", 20, 5));
        Unit root = default;

        // act
        var error = await Record.ExceptionAsync(() => PlanNode.RunAsync(plan, root).AsTask());

        // assert
        if (bodyOutcome == "failure")
        {
            var aggregate = Assert.IsType<CleanupException>(error);
            AssertDiagnostic(aggregate, "FOAM917");
            AssertSite(aggregate, "Foam.Tests.RuntimeDiagnosticTests.ReleaseStep", "Workflow.cs(21,7)");
            Assert.Equal(bodyFailure, aggregate.BodyFailure);
            error = aggregate.InnerException;
        }
        var cause = Assert.IsType<InvalidOperationException>(error);
        AssertDiagnostic(cause, "FOAM906");
        AssertSite(cause, "Foam.Tests.RuntimeDiagnosticTests.ReleaseStep", "Workflow.cs(21,7)");
    }

    [Fact]
    public async Task FluentCleanup_Should_NotReportAnInterfaceAsStep_When_ReleaseFails()
    {
        // arrange
        var step = Using(new ValueStep(), static _ => new ValueStep(), static _ => new ReleaseStep());

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken)
        );

        // assert
        AssertDiagnostic(error, "FOAM906");
        Assert.False(error.Data.Contains("foam.step"));
        Assert.DoesNotContain("Step '", error.Message);
    }

    [Fact]
    public async Task Run_Should_ReportOnlyTheLocation_When_ANonStepRootProvidesNull()
    {
        // arrange
        var resource = PlanNode.Ok<string, string>(value: null!);
        var plan = PlanNode.Provide(resource, PlanNode.Ok<string, int>(1), new("Workflow.cs", 13, 5));
        var root = "not-a-step";

        // act
        var error = await Assert.ThrowsAsync<ArgumentNullException>(() => PlanNode.RunAsync(plan, root).AsTask());

        // assert
        AssertDiagnostic(error, "FOAM907");
        Assert.False(error.Data.Contains("foam.step"));
        Assert.Equal("Workflow.cs(13,5)", error.Data["foam.location"]);
    }

    [Fact]
    public async Task RunAsync_Should_ReportTheCleanupSite_When_ReleaseFailsAfterSuspending()
    {
        // arrange
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var bodyFailure = Error(Secret);
        var body = PlanNode.Fail<Unit, int>((ref _, _) => bodyFailure);
        var release =
            PlanNode.CallAsync<Unit, SuspendedReleaseStep, Unit>(
                (ref _, _) => new(gate.Task),
                location: new("Workflow.cs", 21, 7));
        var plan = PlanNode.Finally(body, release, new("Workflow.cs", 20, 5));

        // act
        var pending = PlanNode.RunAsync(plan, default);
        Assert.False(pending.IsCompleted);
        gate.SetResult();
        var error = await Assert.ThrowsAsync<CleanupException>(async () => await pending);

        // assert
        AssertDiagnostic(error, "FOAM917");
        AssertSite(error, "Foam.Tests.RuntimeDiagnosticTests.SuspendedReleaseStep", "Workflow.cs(21,7)");
        Assert.Equal(bodyFailure, error.BodyFailure);
        var cause = Assert.IsType<InvalidOperationException>(error.InnerException);
        AssertDiagnostic(cause, "FOAM906");
        AssertSite(cause, "Foam.Tests.RuntimeDiagnosticTests.SuspendedReleaseStep", "Workflow.cs(21,7)");
    }

    [Fact]
    public async Task Run_Should_ReportTheUsingLocation_When_TheFailingReleaseHasNoLocation()
    {
        // arrange
        var acquired = PlanNode.Ok<Unit, int>(1);
        var resource = PlanNode.Parameter<int>("resource");
        var body = PlanNode.Lambda(resource, PlanNode.Ok<Unit, int>(2));
        var release = PlanNode.Lambda(
            resource,
            PlanNode.CallAsync<Unit, ReleaseStep, Unit>(static (ref _, _) => new()));
        var plan = PlanNode.Using(acquired, body, release, new("Workflow.cs", 24, 9));
        Unit root = default;

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => PlanNode.RunAsync(plan, root).AsTask());

        // assert
        AssertDiagnostic(error, "FOAM906");
        AssertSite(error, "Foam.Tests.RuntimeDiagnosticTests.ReleaseStep", "Workflow.cs(24,9)");
    }

    [Fact]
    public async Task RunAsync_Should_ReportTheClosedStepType_When_AGenericStepMissesAService()
    {
        // arrange
        var leaf = new GenericServiceDiagnosticStep<string>("not-a-service");

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await TestExecutor.ExecuteAsync(leaf, cancellationToken: TestContext.Current.CancellationToken)
        );

        // assert
        AssertDiagnostic(error, "FOAM904");
        AssertSite(error, "Foam.Tests.GenericServiceDiagnosticStep<string>", "DiagnosticSteps.cs(41,17)");
    }

    [Fact]
    public void Update_Should_ReportTheDiagnostic_When_AnOkExpressionIsRemoved()
    {
        // arrange
        var node = PlanNode.Ok<Unit, int>(PlanNode.Ok<Unit, int>(1));

        // act
        var error = Assert.Throws<ArgumentNullException>(() => node.Update(null));

        // assert
        AssertDiagnostic(error, "FOAM909");
    }

    [Fact]
    public void Plan_Should_ReportTheDiagnostic_When_TheCalleeFactoryReturnsNull()
    {
        // arrange
        var call = PlanNode.Call<Unit, ValueStep, int>(static (ref _, _) => new(), static () => null!);

        // act
        var error = Assert.Throws<InvalidOperationException>(() => _ = call.Plan);

        // assert
        AssertDiagnostic(error, "FOAM910");
    }

    [Fact]
    public void CallAsync_Should_ReportTheDiagnostic_When_DeclaredErrorsContainsNull()
    {
        // arrange
        Type[] declaredErrors = [null!];

        // act
        var error =
            Assert.Throws<ArgumentException>(() =>
                PlanNode.CallAsync<Unit, ValueStep, int>(
                    static (ref _, _) => new(),
                    declaredErrors: [.. declaredErrors])
            );

        // assert
        AssertDiagnostic(error, "FOAM913");
    }

    [Fact]
    public void VisitAndConvert_Should_ReportTheDiagnostic_When_TheReplacementHasTheWrongNodeKind()
    {
        // arrange
        var source = PlanNode.Ok<Unit, int>(1);
        var visitor = new ReplaceWithFailure();

        // act
        var error = Assert.Throws<ArgumentException>(() => visitor.VisitAndConvert(source));

        // assert
        AssertDiagnostic(error, "FOAM915");
        Assert.Contains("'Foam.FailNode<Foam.Unit, int>'", error.Message);
        Assert.Contains("'Foam.OkNode<Foam.Unit, int>'", error.Message);
    }

    [Fact]
    public async Task Run_Should_ReportOnlyTheLocation_When_AReleaseHasAnInterfaceType()
    {
        // arrange
        var body = PlanNode.Ok<Unit, int>(1);
        var release = PlanNode.CallAsync<Unit, IStep<Unit>, Unit>(static (ref _, _) => new ReleaseStep());
        var plan = PlanNode.Finally(body, release, new("Workflow.cs", 24, 9));
        Unit root = default;

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => PlanNode.RunAsync(plan, root).AsTask());

        // assert
        AssertDiagnostic(error, "FOAM906");
        Assert.Equal("Workflow.cs(24,9)", error.Data["foam.location"]);
        Assert.False(error.Data.Contains("foam.step"));
        Assert.StartsWith("[FOAM906] At 'Workflow.cs(24,9)':", error.Message);
    }

    [Fact]
    public async Task Run_Should_ReportOnlyTheLocation_When_AReleaseHasAnAbstractType()
    {
        // arrange
        var body = PlanNode.Ok<Unit, int>(1);
        var release = PlanNode.CallAsync<Unit, AbstractRelease, Unit>(static (ref _, _) => new ConcreteRelease());
        var plan = PlanNode.Finally(body, release, new("Workflow.cs", 24, 9));
        Unit root = default;

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => PlanNode.RunAsync(plan, root).AsTask());

        // assert
        AssertDiagnostic(error, "FOAM906");
        Assert.Equal("Workflow.cs(24,9)", error.Data["foam.location"]);
        Assert.False(error.Data.Contains("foam.step"));
        Assert.StartsWith("[FOAM906] At 'Workflow.cs(24,9)':", error.Message);
    }

    private abstract class AbstractRelease : IStep<Unit>
    {
        private static readonly Plan<AbstractRelease, Unit> s_plan = new(
            PlanNode.LeafAsync<AbstractRelease, Unit>(
                static (ref step, context) => new(step.Execute(context)),
                CallContract.Empty,
                [],
                isSynchronous: true));

        IPlan<Unit> IStep<Unit>.Plan => s_plan;

        public abstract Result<Unit> Execute(StepContext context);
    }

    private sealed class ConcreteRelease : AbstractRelease
    {
        public override Result<Unit> Execute(StepContext context) => Error(Secret);
    }

    private sealed class ReplaceWithFailure : PlanVisitor
    {
        public override PlanNode Visit(PlanNode node) => PlanNode.Fail<Unit, int>(static (ref _, _) => Error(Secret));
    }

    private sealed record SuspendedReleaseStep(Task Gate) : IStep<Unit>
    {
        private static readonly Plan<SuspendedReleaseStep, Unit> s_plan = new(
            PlanNode.LeafAsync<SuspendedReleaseStep, Unit>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<Unit> IStep<Unit>.Plan => s_plan;

        private async ValueTask<Result<Unit>> Execute(StepContext context)
        {
            await Gate;
            return Error(Secret);
        }
    }

    private readonly record struct ValueStep : IStep<int>
    {
        private static readonly Plan<ValueStep, int> s_plan = new(
            PlanNode.LeafAsync<ValueStep, int>(
                static (ref step, context) => new(step.Execute(context)),
                CallContract.Empty,
                [],
                isSynchronous: true));

        IPlan<int> IStep<int>.Plan => s_plan;

        public Result<int> Execute(StepContext context) => Ok(1);
    }

    private readonly record struct DefaultLeaf : IStep<int>
    {
        private static readonly Plan<DefaultLeaf, int> s_plan = new(
            PlanNode.LeafAsync<DefaultLeaf, int>(
                static (ref step, context) => new(step.Execute(context)),
                CallContract.Empty,
                [],
                isSynchronous: true));

        IPlan<int> IStep<int>.Plan => s_plan;

        public Result<int> Execute(StepContext context) => default;
    }

    private readonly record struct ReleaseStep : IStep<Unit>
    {
        private static readonly Plan<ReleaseStep, Unit> s_plan = new(
            PlanNode.LeafAsync<ReleaseStep, Unit>(
                static (ref step, context) => new(step.Execute(context)),
                CallContract.Empty,
                [],
                isSynchronous: true));

        IPlan<Unit> IStep<Unit>.Plan => s_plan;

        public Result<Unit> Execute(StepContext context) => Error(Secret);
    }

    private static void AssertDiagnostic(Exception error, string code)
    {
        var url = $"https://chillicream.com/docs/foam/diagnostics/{code.ToLowerInvariant()}";
        var path = $"docs/diagnostics/{code.ToLowerInvariant()}.md";
        Assert.Equal(code, error.Data["foam.code"]);
        Assert.Equal(path, error.Data["foam.docs"]);
        Assert.Equal(url, error.HelpLink);
        Assert.StartsWith($"[{code}] ", error.Message);
        Assert.EndsWith($"See {url} or {path} in the Foam package.", error.Message);
        Assert.DoesNotContain('\r', error.Message);
        Assert.DoesNotContain('\n', error.Message);
        Assert.DoesNotContain(Secret, error.Message);
    }

    private static void AssertUnsited(Exception error)
    {
        Assert.False(error.Data.Contains("foam.step"));
        Assert.False(error.Data.Contains("foam.location"));
    }

    private static void AssertSite(Exception error, string step, string location)
    {
        Assert.Equal(step, error.Data["foam.step"]);
        Assert.Equal(location, error.Data["foam.location"]);
        Assert.Contains($"Step '{step}' at '{location}'", error.Message);
    }
}

file sealed class FileLocalService<T>;
