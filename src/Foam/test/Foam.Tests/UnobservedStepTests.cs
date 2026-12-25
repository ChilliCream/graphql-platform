using Foam.Resilience;

namespace Foam.Tests;

public sealed class UnobservedStepTests
{
    [Fact]
    public void StepTypes_Should_BeUnobserved_When_FoamDoesNotExposeThem()
    {
        // arrange
        var types = new[] { typeof(IStep).Assembly, typeof(TimedOut).Assembly }.SelectMany(static assembly =>
            assembly.GetTypes()
        );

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

    [Theory]
    [InlineData(typeof(Result<>), true)]
    [InlineData(typeof(Retry<,>), false)]
    [InlineData(typeof(Timeout<>), false)]
    public void StepTypes_Should_BeUnobservedOnlyForResult_When_UsersSeeThem(Type type, bool expected)
    {
        // act
        var unobserved = typeof(IUnobservedStep).IsAssignableFrom(type);

        // assert
        Assert.Equal(expected, unobserved);
    }
}
