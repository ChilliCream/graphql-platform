using Microsoft.Extensions.DependencyInjection;
using Mocha.Mediator;
using static Foam.Flow;

namespace Foam.Mocha.Tests;

public class NestedResultTests
{
    [Theory]
    [InlineData(1, typeof(AssignSeat.Assigned))]
    [InlineData(2, typeof(AssignSeat.AlreadyAssigned))]
    public async Task QueryAsync_Should_PreserveTheSelectedUnion_When_AssignmentSucceeds(int seat, Type expectedCase)
    {
        // arrange
        await using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        GetSeatAssignment.Result result = await sender.QueryAsync(
            new GetSeatAssignment(seat), TestContext.Current.CancellationToken);

        // assert
        var success = Assert.IsType<AssignSeat.Success>(result.Value);
        Assert.IsType(expectedCase, success.Value);
        Assert.Equal(seat, success switch
        {
            AssignSeat.Assigned assigned => assigned.Seat,
            AssignSeat.AlreadyAssigned alreadyAssigned => alreadyAssigned.Seat,
            null => throw new InvalidOperationException("The seat assignment has no success case.")
        });
    }

    [Fact]
    public async Task QueryAsync_Should_ReturnTheDeclaredError_When_AssignmentFails()
    {
        // arrange
        await using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        GetSeatAssignment.Result result = await sender.QueryAsync(
            new GetSeatAssignment(0), TestContext.Current.CancellationToken);

        // assert
        Assert.True(result is AssignmentUnavailable { Seat: 0 });
    }

    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddMediator().AddContractSteps();
        return services.BuildServiceProvider(validateScopes: true);
    }
}

internal sealed record AssignmentUnavailable(int Seat);

[Step]
internal readonly partial record struct AssignSeat(int Seat)
{
    internal sealed record Assigned(int Seat);

    internal sealed record AlreadyAssigned(int Seat);

    internal union Success(Assigned, AlreadyAssigned);

    private Result<Success> Execute()
        => Seat switch
        {
            0 => Error(new AssignmentUnavailable(Seat)),
            1 => Ok<Success>(new Assigned(Seat)),
            _ => Ok<Success>(new AlreadyAssigned(Seat))
        };
}

[Step]
internal sealed partial record GetSeatAssignment(int Seat) : IQuery<GetSeatAssignment.Result>
{
    private IStep<AssignSeat.Success> Execute() => Steps.AssignSeat(Seat);
}
