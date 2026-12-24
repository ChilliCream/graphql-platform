namespace Foam.Testing.Tests;

public sealed class UnobservedStepTests
{
    [Fact]
    public void StepTypes_Should_BeUnobserved_When_FoamTestingDoesNotExposeThem()
    {
        // arrange
        var types = typeof(StepGate).Assembly.GetTypes();

        // act
        var steps = types
            .Where(static type =>
                !type.IsVisible
                && !type.IsInterface
                && type.GetInterfaces()
                    .Any(static contract =>
                        contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IStep<>)
                    )
            )
            .ToArray();

        // assert
        Assert.NotEmpty(steps);
        Assert.Empty(
            steps
                .Where(static type => !typeof(IUnobservedStep).IsAssignableFrom(type))
                .Select(static type => type.FullName));
    }
}
