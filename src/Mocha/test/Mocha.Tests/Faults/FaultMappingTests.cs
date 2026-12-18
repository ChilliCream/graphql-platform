using Mocha.Configuration.Faults;
using Mocha.Events;

namespace Mocha.Tests;

public class FaultMappingTests
{
    [Fact]
    public void ToNotAcknowledged_Should_HideExceptionText_When_FaultHasException()
    {
        // arrange
        var fault = FaultInfo.From(
            Guid.NewGuid(),
            DateTimeOffset.UtcNow,
            new InvalidOperationException("internal detail"));

        // act
        var notAcknowledged = fault.ToNotAcknowledged("correlation-1", "message-1");

        // assert
        Assert.Equal(
            new NotAcknowledgedEvent(
                "correlation-1",
                "message-1",
                "Exception",
                "The message faulted with an exception of type System.InvalidOperationException"),
            notAcknowledged);
    }

    [Fact]
    public void ToNotAcknowledged_Should_KeepMissingIdentifiers_When_MessageHasNone()
    {
        // arrange
        var fault = FaultInfo.From(
            Guid.NewGuid(),
            DateTimeOffset.UtcNow,
            new ArgumentNullException("value"));

        // act
        var notAcknowledged = fault.ToNotAcknowledged(null, null);

        // assert
        Assert.Equal(
            new NotAcknowledgedEvent(
                null,
                null,
                "Exception",
                "The message faulted with an exception of type System.ArgumentNullException"),
            notAcknowledged);
    }

    [Fact]
    public void ToNotAcknowledged_Should_LeaveTypeEmpty_When_FaultHasNoException()
    {
        // arrange
        var fault = new FaultInfo(Guid.NewGuid(), DateTimeOffset.UtcNow, "Custom", []);

        // act
        var notAcknowledged = fault.ToNotAcknowledged("correlation-1", "message-1");

        // assert
        Assert.Equal(
            new NotAcknowledgedEvent(
                "correlation-1",
                "message-1",
                "Custom",
                "The message faulted with an exception of type "),
            notAcknowledged);
    }

    [Fact]
    public void AddFault_Should_WriteFaultHeaders_When_FaultHasException()
    {
        // arrange
        var timestamp = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
        var fault = new FaultInfo(
            Guid.NewGuid(),
            timestamp,
            "Exception",
            [
                new FaultExceptionInfo(
                    "System.InvalidOperationException",
                    "at Handler",
                    "internal detail",
                    "Shop")
            ]);
        var headers = new Headers();

        // act
        headers.AddFault(fault);

        // assert
        Assert.Equal(MessageKind.Fault, headers.Get(MessageHeaders.MessageKind));
        Assert.Equal(
            "System.InvalidOperationException",
            headers.Get(MessageHeaders.Fault.ExceptionType));
        Assert.Equal("internal detail", headers.Get(MessageHeaders.Fault.Message));
        Assert.Equal("at Handler", headers.Get(MessageHeaders.Fault.StackTrace));
        Assert.Equal(
            "2026-03-04T05:06:07.0000000+00:00",
            headers.Get(MessageHeaders.Fault.Timestamp));
        Assert.Equal(5, headers.Count);
    }

    [Fact]
    public void AddFault_Should_WriteKindAndTimestampOnly_When_FaultHasNoException()
    {
        // arrange
        var timestamp = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
        var fault = new FaultInfo(Guid.NewGuid(), timestamp, "Custom", []);
        var headers = new Headers();

        // act
        headers.AddFault(fault);

        // assert
        Assert.Equal(MessageKind.Fault, headers.Get(MessageHeaders.MessageKind));
        Assert.Equal(
            "2026-03-04T05:06:07.0000000+00:00",
            headers.Get(MessageHeaders.Fault.Timestamp));
        Assert.Equal(2, headers.Count);
    }
}
