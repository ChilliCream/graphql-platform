using Foam.WrapperFixtures;
using Microsoft.Extensions.DependencyInjection;
using static Foam.WrapperFixtures.Steps;

namespace Foam.Resilience.Tests;

public sealed class ImportedWrapperValidationTests
{
    [Theory]
    [InlineData("primary", 42)]
    [InlineData("label", 7)]
    [InlineData("named", 42)]
    public async Task Validate_Should_ReportUncheckedPick_When_AllServicesAreRegistered(string form, int expected)
    {
        // arrange
        var provider = new Probe(registered: true);

        // act
        var (result, run) = EvaluatePick(form, provider);

        // assert
        Assert.Equal(expected, (await run).Value);
        Assert.Empty(result.MissingServices);
        AssertUncheckedPick(result);
    }

    [Theory]
    [InlineData("primary", 0)]
    [InlineData("named", 1)]
    public async Task Validate_Should_ReportUncheckedPick_When_TheDispatchedChildNeedsAMissingService(
        string form,
        int visibleMissingServices)
    {
        // arrange
        var provider = new Probe(registered: false);

        // act
        var (result, run) = EvaluatePick(form, provider);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => run.AsTask());

        // assert
        Assert.StartsWith("[FOAM904]", error.Message, StringComparison.Ordinal);
        Assert.Equal(
            Enumerable.Repeat(typeof(PickService), visibleMissingServices),
            result.MissingServices.Select(static missing => missing.ServiceType));
        AssertUncheckedPick(result);
    }

    [Fact]
    public async Task Validate_Should_CheckAVisibleChild_When_TheHandwrittenFactoryDoesNotProveItIsUsed()
    {
        // arrange
        var provider = new Probe(registered: false);

        // act
        var (result, run) = EvaluatePick("label", provider);

        // assert
        Assert.Equal(7, (await run).Value);
        Assert.Equal(typeof(PickService), Assert.Single(result.MissingServices).ServiceType);
        AssertUncheckedPick(result);
    }

    [Fact]
    public void Validate_Should_ReportBothCallSites_When_AnImportedDispatchIsShared()
    {
        // arrange
        SourceLocation firstSite = new("Consumer.cs", 8, 12);
        SourceLocation secondSite = new("Consumer.cs", 9, 16);
        var first = CallPick(firstSite);
        var second = CallPick(secondSite);
        var plan = new Plan<PickPrimary, int>(
            PlanNode.Then(first, PlanNode.Lambda(PlanNode.Parameter<int>("ignored"), second)));

        // act
        var result = plan.Validate(new Probe(registered: true));

        // assert
        Assert.Collection(
            result.UncheckedSteps,
            site => Assert.Equal(firstSite, site.Location),
            site => Assert.Equal(secondSite, site.Location));
        var message = Assert.Throws<InvalidOperationException>(result.ThrowIfInvalid).Message;
        Assert.Contains("Consumer.cs(8,12)", message, StringComparison.Ordinal);
        Assert.Contains("Consumer.cs(9,16)", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_Should_LeaveLocationUnknown_When_TheDispatchAndItsCallerHaveNone()
    {
        // arrange
        var inner = CallPick(location: null);
        var outer =
            PlanNode.Call<PickLabel, PickPrimary, int>(
                static (ref _, _) => new PickPrimary(),
                () => inner,
                contract: CallContract.Empty,
                location: new("Outer.cs", 3, 5));
        var plan = new Plan<PickLabel, int>(outer);

        // act
        var result = plan.Validate(new Probe(registered: true));

        // assert
        Assert.Null(Assert.Single(result.UncheckedSteps).Location);
    }

    [Fact]
    public void Validate_Should_LeaveLocationUnknown_When_AnUnlocatedDispatchIsTheRoot()
    {
        // arrange
        var plan = WrapperFixtures.Pick<int>.Plan;

        // act
        var result = plan.Validate(new Probe(registered: true));

        // assert
        Assert.Null(Assert.Single(result.UncheckedSteps).Location);
    }

    private static CallNode<PickPrimary, WrapperFixtures.Pick<int>, int> CallPick(SourceLocation? location)
        => PlanNode.Call<PickPrimary, WrapperFixtures.Pick<int>, int>(
            static (ref _, _) => new(new PickFine(), new PickFine()),
            static () => WrapperFixtures.Pick<int>.Plan.Root,
            contract: CallContract.Empty,
            location: location);

    private static (PlanValidationResult Validation, ValueTask<Result<int>> Run) EvaluatePick(
        string form,
        Probe provider)
    {
        return form switch
        {
            "primary" => (
                PickPrimary.Plan.Validate(provider),
                TestExecutor.ExecuteAsync(new PickPrimary(), provider, TestContext.Current.CancellationToken)),
            "label" => (
                PickLabel.Plan.Validate(provider),
                TestExecutor.ExecuteAsync(new PickLabel(), provider, TestContext.Current.CancellationToken)),
            "named" => (
                PickNamed.Plan.Validate(provider),
                TestExecutor.ExecuteAsync(new PickNamed(), provider, TestContext.Current.CancellationToken)),
            _ => throw new ArgumentOutOfRangeException(nameof(form))
        };
    }

    private static void AssertUncheckedPick(PlanValidationResult result)
    {
        var stepType = typeof(WrapperFixtures.Pick<int>);
        var site = Assert.Single(result.UncheckedSteps);
        Assert.Equal(stepType, site.StepType);
        Assert.NotNull(site.Location);
        var location = site.Location.Value;
        Assert.EndsWith("ImportedWrapperValidationTests.cs", location.Path, StringComparison.Ordinal);
        var message = Assert.Throws<InvalidOperationException>(result.ThrowIfInvalid).Message;
        Assert.StartsWith("[FOAM922]", message, StringComparison.Ordinal);
        Assert.Contains(
            $"The service requirements of 'Foam.WrapperFixtures.Pick<int>' at {location.Path}({location.Line},{location.Column}) are not fully declared.",
            message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validate_Should_ReportUncheckedChild_When_FactoryInputsDoNotMatchTheConstructorOrder()
    {
        // arrange
        var provider = new Probe(registered: false);

        // act
        var result = PickReordered.Plan.Validate(provider);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TestExecutor.ExecuteAsync(new PickReordered(), provider, TestContext.Current.CancellationToken).AsTask()
        );

        // assert
        Assert.StartsWith("[FOAM904]", error.Message, StringComparison.Ordinal);
        Assert.Empty(result.MissingServices);
        Assert.Equal(typeof(WrapperFixtures.ReorderedPick<int>), Assert.Single(result.UncheckedSteps).StepType);
    }

    [Theory]
    [InlineData("guarded")]
    [InlineData("tagged")]
    [InlineData("swapped")]
    [InlineData("default")]
    [InlineData("extension")]
    [InlineData("params")]
    public async Task Validate_Should_ReportUncheckedFactory_When_AllServicesAreRegistered(string form)
    {
        // arrange
        var provider = new Probe(registered: true);

        // act
        var (result, run, wrapper) = EvaluateFactory(form, provider);

        // assert
        Assert.Equal(42, (await run).Value);
        AssertUncheckedFactory(result, wrapper);
    }

    [Theory]
    [InlineData("guarded")]
    [InlineData("tagged")]
    [InlineData("swapped")]
    [InlineData("default")]
    [InlineData("extension")]
    [InlineData("params")]
    public async Task Validate_Should_ReportUncheckedFactory_When_TheRuntimeServiceIsMissing(string form)
    {
        // arrange
        var provider = new Probe(registered: false);

        // act
        var (result, run, wrapper) = EvaluateFactory(form, provider);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => run.AsTask());

        // assert
        Assert.StartsWith("[FOAM904]", error.Message, StringComparison.Ordinal);
        AssertUncheckedFactory(result, wrapper);
    }

    private static (PlanValidationResult Validation, ValueTask<Result<int>> Run, Type Wrapper) EvaluateFactory(
        string form,
        Probe provider)
    {
        return form switch
        {
            "guarded" => (
                UseGuarded.Plan.Validate(provider),
                TestExecutor.ExecuteAsync(new UseGuarded(), provider, TestContext.Current.CancellationToken),
                typeof(WrapperFixtures.Guarded)),
            "tagged" => (
                UseTagged.Plan.Validate(provider),
                TestExecutor.ExecuteAsync(new UseTagged(), provider, TestContext.Current.CancellationToken),
                typeof(WrapperFixtures.Tagged)),
            "swapped" => (
                UseSwapped.Plan.Validate(provider),
                TestExecutor.ExecuteAsync(new UseSwapped(), provider, TestContext.Current.CancellationToken),
                typeof(WrapperFixtures.Swapped)),
            "default" => (
                UseDefaultChild.Plan.Validate(provider),
                TestExecutor.ExecuteAsync(new UseDefaultChild(), provider, TestContext.Current.CancellationToken),
                typeof(WrapperFixtures.DefaultChild)),
            "extension" => (
                UseExtensionFactory.Plan.Validate(provider),
                TestExecutor.ExecuteAsync(new UseExtensionFactory(), provider, TestContext.Current.CancellationToken),
                typeof(WrapperFixtures.DefaultChild)),
            "params" => (
                UseParamsChild.Plan.Validate(provider),
                TestExecutor.ExecuteAsync(new UseParamsChild(), provider, TestContext.Current.CancellationToken),
                typeof(WrapperFixtures.ParamsChild)),
            _ => throw new ArgumentOutOfRangeException(nameof(form))
        };
    }

    private static void AssertUncheckedFactory(PlanValidationResult result, Type wrapper)
    {
        Assert.Equal(wrapper, Assert.Single(result.UncheckedSteps).StepType);
        Assert.StartsWith(
            "[FOAM922]",
            Assert.Throws<InvalidOperationException>(result.ThrowIfInvalid).Message,
            StringComparison.Ordinal);
    }

    private sealed class Probe(bool registered) : IServiceProvider, IServiceProviderIsService
    {
        public bool IsService(Type serviceType)
            => registered
            && (serviceType == typeof(PickService) || serviceType == typeof(WrapperFixtures.WrapperService));

        public object? GetService(Type serviceType)
            => !IsService(serviceType) ? null
            : serviceType == typeof(PickService) ? new PickService() : new WrapperFixtures.WrapperService();
    }
}

[Step]
internal sealed partial record PickPrimary
{
    private IStep<int> Execute() => Pick(new PickNeedsService(), new PickFine());
}

[Step]
internal sealed partial record PickLabel
{
    private IStep<int> Execute() => Pick(new PickFine(), new PickNeedsService());
}

[Step]
internal sealed partial record PickNamed
{
    private IStep<int> Execute() => Pick(label: new PickFine(), primary: new PickNeedsService());
}

[Step]
internal sealed partial record PickReordered
{
    private IStep<int> Execute() => ReorderedPick(primary: new PickNeedsService(), label: new PickFine());
}

[Step]
internal sealed partial record PickNeedsService
{
    private int Execute(PickService service) => 42;
}

[Step]
internal sealed partial record PickFine
{
    private int Execute() => 7;
}

internal sealed class PickService;

[Step]
internal sealed partial record UseGuarded
{
    private IStep<int> Execute() => Guarded(new PickFine());
}

[Step]
internal sealed partial record UseTagged
{
    private IStep<int> Execute() => Tagged(primary: new PickNeedsService(), label: new PickFine(), tag: 1);
}

[Step]
internal sealed partial record UseSwapped
{
    private IStep<int> Execute() => Swapped(label: new PickNeedsService(), primary: new PickFine());
}

[Step]
internal sealed partial record UseDefaultChild
{
    private IStep<int> Execute() => DefaultChild(new PickNeedsService());
}

[Step]
internal sealed partial record UseExtensionFactory
{
    private IStep<int> Execute() => new PickNeedsService().DefaultChild();
}

[Step]
internal sealed partial record UseParamsChild
{
    private IStep<int> Execute() => ParamsChild(new PickNeedsService(), new[] { 1 });
}
