using Foam.Tests.Projects;

namespace Foam.Tests;

public class ExecutionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_RunAllStylesInOrder_When_RenameSucceeds(bool suspend)
    {
        // arrange
        var store = new Store { Suspend = suspend };
        var context = StepRuntime.Default.CreateContext(store, TestContext.Current.CancellationToken);

        // act
        var fluent = await context.InvokeAsync(new RenameWithMethods(1, "Next"));
        var grouped = await context.InvokeAsync(new RenameWithGroupedLambda(1, "Next"));
        var query = await context.InvokeAsync(new RenameWithLinq(1, "Next"));
        var operators = await context.InvokeAsync(new RenameWithOperators(1, "Next"));

        // assert
        Assert.Equal(new Project(1, "Next"), fluent.Value);
        Assert.Equal(fluent.Value, grouped.Value);
        Assert.Equal(fluent.Value, query.Value);
        Assert.Equal(fluent.Value, operators.Value);
        Assert.Equal(Enumerable.Repeat(new[] { "lookup", "check", "rename", "save" }, 4).SelectMany(a => a), store.Log);
    }

    [Theory]
    [InlineData(0, false, false, typeof(Missing), "lookup")]
    [InlineData(1, true, false, typeof(Denied), "lookup,check")]
    [InlineData(1, false, true, typeof(Conflict), "lookup,check,rename,save")]
    public async Task RunAsync_Should_StopAtFirstFailure_When_AClauseFails(
        int id, bool deny, bool conflict, Type expected, string trace)
    {
        // arrange
        var store = new Store { Suspend = true, Deny = deny, Conflict = conflict };
        var context = StepRuntime.Default.CreateContext(store, TestContext.Current.CancellationToken);

        // act
        var result = await context.InvokeAsync(new RenameWithLinq(id, "After"));

        // assert
        var error = result.Error;
        Assert.IsType(expected, error.Value);
        Assert.Equal(trace.Split(','), store.Log);
    }

    [Fact]
    public async Task RunAsync_Should_PreserveErrorType_When_RunningConcreteRecord()
    {
        // arrange
        var executor = new StepExecutor(new Store());

        // act
        var result = await executor.ExecuteAsync(new Lookup(0), TestContext.Current.CancellationToken);

        // assert
        Assert.False(result.IsOk);
        Assert.True(result is Missing { Id: 0 });
        Assert.Throws<InvalidOperationException>(() => result.Value);
    }

    [Fact]
    public async Task RunAsync_Should_RunLeafSteps_When_NoCompositionIsNeeded()
    {
        // arrange
        var context = StepRuntime.Default.CreateContext(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var query = await context.InvokeAsync(new Direct(3));
        var command = await context.InvokeAsync(new AsyncMessage(0));

        // assert
        Assert.Equal(3, query.Value);
        Assert.Equal(new Missing(0), command.Error.Value);
    }

    [Fact]
    public async Task RunAsync_Should_TranslateMissingProject_When_RecoveryIsDeclared()
    {
        // arrange
        var context = StepRuntime.Default.CreateContext(new Store(), TestContext.Current.CancellationToken);

        // act
        var missing = await context.InvokeAsync(new Title(0));
        var existing = await context.InvokeAsync(new Title(1));

        // assert
        Assert.Equal("Default", missing.Value);
        Assert.Equal("Start", existing.Value);
    }

    [Fact]
    public async Task RunAsync_Should_ResolveServicesOnlyOnExecution_When_PlanIsConstructed()
    {
        // arrange
        var store = new Store();
        var work = new RenameWithOperators(3, "New").BuildFluent();
        var before = store.Log.Count;

        // act
        var value = await TestExecutor.ExecuteAsync(work, store, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(0, before);
        Assert.Equal("New", value.Value.Name);
        Assert.Equal(["lookup", "check", "rename", "save"], store.Log);
    }

    [Fact]
    public void Root_Should_ExposeTheCompositionShape_When_NoProviderExists()
    {
        // arrange
        var plan = RenameWithOperators.Plan;

        // act
        var root = plan.Root;

        // assert
        Assert.Equal(PlanNodeType.Then, root.NodeType);
        Assert.Equal(typeof(Project), root.Type);
        Assert.Same(root, RenameWithOperators.Plan.Root);
    }

    [Fact]
    public async Task RunAsync_Should_SkipAllWork_When_AlreadyCanceled()
    {
        // arrange
        var store = new Store();
        using var request = new CancellationTokenSource();
        var context = StepRuntime.Default.CreateContext(store, request.Token);
        request.Cancel();

        // act
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            context.InvokeAsync(new RenameWithMethods(1, "n")).AsTask()
        );

        // assert
        Assert.Equal(request.Token, error.CancellationToken);
        Assert.Empty(store.Log);
    }
}
