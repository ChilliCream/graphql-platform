using static Foam.Flow;

namespace Foam.Tests.DeclaredErrors;

public class DeclaredErrorTests
{
    [Fact]
    public async Task OrElse_Should_ExposeTheReintroducedTag_When_TheRecoveryStepFailsWithTheSameDeclaredType()
    {
        // arrange
        var step = new RetryReservation(new SeatUnavailable(7));

        // act
        var outcome = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(typeof(ReservationFailure), outcome.Error.Type);
        Assert.Equal(new SeatUnavailable(8), outcome.Error.Value);
    }

    [Fact]
    public void Result_Should_RejectAnUndeclaredTag_When_ThePayloadMatchesADeclaredType()
    {
        // arrange
        var unavailable = new SeatUnavailable(7);
        var failure = Error<ReservationFailure>(unavailable);

        // act
        var error = Assert.Throws<InvalidOperationException>(() => TranslateReservationError.Result.From(failure));

        // assert
        Assert.Equal($"Unexpected failure '{typeof(ReservationFailure)}' in {typeof(TranslateReservationError)}.",
            error.Message);
    }

    [Fact]
    public void Result_Should_RejectTheUninitializedCarrier_When_TheFailureIsDefault()
    {
        // arrange
        var failure = default(Failure);

        // act
        var error = Assert.Throws<InvalidOperationException>(() => TranslateReservationError.Result.From(failure));

        // assert
        Assert.Equal("FOAM901", error.Data["foam.code"]);
    }
}

internal abstract record ReservationFailure(int Seat);

internal sealed record SeatUnavailable(int Seat) : ReservationFailure(Seat);

internal sealed record ReservationDenied(int Seat);

internal static partial class Reservations
{
    [Step]
    internal sealed partial record CheckReservation(SeatUnavailable Unavailable, bool UseBaseTag)
    {
        private Result<int> Execute() => UseBaseTag ? Error<ReservationFailure>(Unavailable) : Error(Unavailable);
    }
}

[Step]
internal sealed partial record TranslateReservationError(SeatUnavailable Unavailable, bool UseBaseTag)
{
    private IStep<int> Execute()
        => Reservations
            .CheckReservation(Unavailable, UseBaseTag)
            .MapError(failure =>
                failure switch
                {
                    ReservationFailure error => new ReservationDenied(error.Seat),
                    _ => failure
                }
            );
}

[Step]
internal sealed partial record RetryReservation(SeatUnavailable Unavailable)
{
    private IStep<int> Execute()
        => Reservations
            .CheckReservation(Unavailable, true)
            .OrElse(failure =>
                failure switch
                {
                    ReservationFailure error => Reservations.CheckReservation(
                        new SeatUnavailable(error.Seat + 1),
                        true),
                    _ => failure
                }
            );
}
