using System.Threading.Channels;

namespace Mocha.Tests.Streams;

public sealed class StreamAssignmentTests
{
    [Fact]
    public void TryBeginRun_Should_NotThrow_When_TheAssignmentIsClosedAtTheSameTime()
    {
        // arrange
        const int attempts = 20_000;
        var ready = Channel.CreateUnbounded<StreamAssignment<FakeRecord>>();
        var record = new FakeRecord(0, 0, []);
        StreamAssignment<FakeRecord> assignment = null!;
        Exception? error = null;
        using var barrier = new Barrier(2);
        var runner = new Thread(
            () =>
            {
                for (var i = 0; i < attempts; i++)
                {
                    barrier.SignalAndWait(TestContext.Current.CancellationToken);

                    // Varies where in the close the runner arrives.
                    Thread.SpinWait(i % 100);
                    error ??= Record.Exception(() => assignment.TryBeginRun(out _));
                    barrier.SignalAndWait(TestContext.Current.CancellationToken);
                }
            });
        runner.Start();

        // act
        for (var i = 0; i < attempts; i++)
        {
            assignment = new StreamAssignment<FakeRecord>(0, ready.Writer, TimeProvider.System);
            assignment.Confirm(0, discard: false);
            assignment.Add(0, record, 1, timestamp: null, consumer: null);
            barrier.SignalAndWait(TestContext.Current.CancellationToken);
            assignment.Close();
            barrier.SignalAndWait(TestContext.Current.CancellationToken);
        }

        runner.Join();

        // assert
        Assert.Null(error);
    }
}
