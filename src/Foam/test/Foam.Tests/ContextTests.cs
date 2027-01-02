using static Foam.Flow;

namespace Foam.Tests.Contexts;

internal sealed record CurrentUser(string Name);

internal static partial class ContextSteps
{
    [Step]
    internal readonly partial record struct OptionalNumber
    {
        private Result<int?> Execute([Scoped] int? number) => Ok(number);
    }
}

[Step]
internal readonly partial record struct DescribeContext
{
    private Result<string> Execute(StepContext context, CancellationToken token, CurrentUser user)
        => context.CancellationToken == token ? Ok(user.Name) : throw new InvalidOperationException();
}

[Step]
internal sealed partial record OuterNumber(int Value)
{
    private IStep<int?> Execute() => Provide(ContextSteps.OptionalNumber(), Value);
}

[Step]
internal readonly partial record struct ContextualNumber
{
    private Result<int> Execute([Scoped] int number) => Ok(number);
}

public class ContextTests
{
    [Fact]
    public async Task RunAsync_Should_SupplyNullableValueTypes_When_TheScopeHasAValue()
    {
        // arrange
        var context = StepRuntime.Default.CreateContext(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var present = await context.InvokeAsync(new OuterNumber(3));
        var absent = await context.InvokeAsync(ContextSteps.OptionalNumber());

        // assert
        Assert.Equal(typeof(int?), OuterNumber.Plan.Root.Type);
        Assert.Equal(3, present.Value);
        Assert.True(absent.IsOk);
        Assert.Null(absent.Value);
    }

    [Fact]
    public async Task RunAsync_Should_ResolveAllInputs_When_TheServiceIsRegistered()
    {
        // arrange
        using var request = new CancellationTokenSource();
        var context = StepRuntime.Default.CreateContext(new Services(new CurrentUser("Reader")), request.Token);

        // act
        var result = await context.InvokeAsync(new DescribeContext());

        // assert
        Assert.Equal("Reader", result.Value);
    }

    [Fact]
    public async Task RunAsync_Should_IdentifyMissingServices_When_NoProviderIsAvailable()
    {
        // arrange
        var context = StepRuntime.Default.CreateContext(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            context.InvokeAsync(new DescribeContext()).AsTask()
        );

        // assert
        Assert.Contains("Cannot resolve service 'Foam.Tests.Contexts.CurrentUser'", error.Message);
        Assert.Equal("FOAM904", error.Data["foam.code"]);
    }

    [Fact]
    public async Task RunAsync_Should_RequireProvision_When_RunningOutsideTheScope()
    {
        // arrange
        var context = StepRuntime.Default.CreateContext(new Services(3), TestContext.Current.CancellationToken);

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            context.InvokeAsync(new ContextualNumber()).AsTask()
        );

        // assert
        Assert.Contains("Cannot resolve scoped resource 'int'", error.Message);
        Assert.Equal("FOAM905", error.Data["foam.code"]);
    }

    [Fact]
    public void Result_Should_RejectValueAndStatusQueries_When_Uninitialized()
    {
        // arrange
        var unknown = default(Result<string?>);

        // act
        var valueError = Record.Exception(() => unknown.Value);
        var statusError = Record.Exception(() => unknown.IsOk);

        // assert
        Assert.IsType<InvalidOperationException>(valueError);
        Assert.IsType<InvalidOperationException>(statusError);
    }

    [Fact]
    public void Failure_Should_RejectValueAndTypeQueries_When_Uninitialized()
    {
        // arrange
        var failure = default(Failure);

        // act
        var valueError = Record.Exception(() => failure.Value);
        var typeError = Record.Exception(() => failure.Type);

        // assert
        Assert.IsType<InvalidOperationException>(valueError);
        Assert.IsType<InvalidOperationException>(typeError);
    }

    private sealed class Services(object value) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == value.GetType() ? value : null;
    }
}
