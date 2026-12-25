using Microsoft.Extensions.DependencyInjection;
using static Foam.Flow;
using static Foam.Resilience.Schedule;

namespace Foam.Resilience.Tests;

public sealed class WrapperValidationTests
{
    [Theory]
    [InlineData("Retry")]
    [InlineData("Timeout")]
    [InlineData("Nested")]
    public void Validate_Should_NotThrow_When_AWrapperPlanHasAllItsServices(string wrapper)
    {
        // arrange
        var probe = new Probe(typeof(WrapperValidationStore));

        // act
        var result = ValidateCaller(wrapper, probe);

        // assert
        result.ThrowIfInvalid();
    }

    [Theory]
    [InlineData("Retry")]
    [InlineData("Timeout")]
    [InlineData("Nested")]
    public void Validate_Should_ReportTheChildSite_When_AWrapperChildNeedsAMissingService(string wrapper)
    {
        // arrange
        var probe = new Probe();

        // act
        var result = ValidateCaller(wrapper, probe);

        // assert
        var missing = Assert.Single(result.MissingServices);
        Assert.Equal(typeof(WrapperValidationStore), missing.ServiceType);
        var site = Assert.Single(missing.Steps);
        Assert.Equal(typeof(WrapperValidationRead), site.StepType);
        var location = Assert.IsType<SourceLocation>(site.Location);
        Assert.EndsWith("WrapperValidationTests.cs", location.Path, StringComparison.Ordinal);
        Assert.True(location.Line > 0);
        Assert.True(location.Column > 0);
        Assert.Empty(result.UncheckedSteps);
    }

    [Fact]
    public void Validate_Should_ReportUncheckedChild_When_RetryIsTheRoot()
    {
        // arrange
        var probe = new Probe();

        // act
        var result = Retry<int, WrapperValidationBusy>.Plan.Validate(probe);

        // assert
        var message = Assert.Throws<InvalidOperationException>(result.ThrowIfInvalid).Message;
        Assert.StartsWith("[FOAM922]", message, StringComparison.Ordinal);
        var stepType = typeof(Retry<int, WrapperValidationBusy>);
        Assert.Equal(stepType, Assert.Single(result.UncheckedSteps).StepType);
        Assert.Contains(
            "The service requirements of 'Foam.Resilience.Retry<int, Foam.Resilience.Tests.WrapperValidationBusy>' at ",
            message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_Should_ReportUncheckedChild_When_TimeoutIsTheRoot()
    {
        // arrange
        var probe = new Probe();

        // act
        var result = Timeout<int>.Plan.Validate(probe);

        // assert
        var message = Assert.Throws<InvalidOperationException>(result.ThrowIfInvalid).Message;
        Assert.StartsWith("[FOAM922]", message, StringComparison.Ordinal);
        Assert.NotEmpty(result.UncheckedSteps);
        Assert.All(result.UncheckedSteps, site => Assert.Equal("TimeoutBody`1", site.StepType.Name));
    }

    private static PlanValidationResult ValidateCaller(string wrapper, Probe probe)
        => wrapper switch
        {
            "Retry" => ValidateRetryCaller.Plan.Validate(probe),
            "Timeout" => ValidateTimeoutCaller.Plan.Validate(probe),
            "Nested" => ValidateNestedCaller.Plan.Validate(probe),
            _ => throw new ArgumentOutOfRangeException(nameof(wrapper))
        };

    private sealed class Probe(params Type[] registered) : IServiceProvider, IServiceProviderIsService
    {
        public bool IsService(Type serviceType) => registered.Contains(serviceType);

        public object? GetService(Type serviceType) => throw new NotSupportedException();
    }
}

[Step]
internal sealed partial record ValidateRetryCaller
{
    private IStep<int> Execute() => new WrapperValidationRead().Retry(On<WrapperValidationBusy>(Recurs(1)));
}

[Step]
internal sealed partial record ValidateTimeoutCaller
{
    private IStep<int> Execute() => new WrapperValidationRead().Timeout(TimeSpan.FromSeconds(1));
}

[Step]
internal sealed partial record ValidateNestedCaller
{
    private IStep<int> Execute() => new ValidateRetryCaller().Timeout(TimeSpan.FromSeconds(1));
}

[Step]
internal sealed partial record WrapperValidationRead
{
    private Result<int> Execute(WrapperValidationStore store) => Error(new WrapperValidationBusy());
}

internal sealed class WrapperValidationStore;

internal sealed record WrapperValidationBusy;
