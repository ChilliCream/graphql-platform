using Mocha.Middlewares;

namespace Mocha.Tests.Middlewares;

public sealed class ReceiveContextTests
{
    [Fact]
    public void Reset_Should_ClearSentAt_When_TheMessageHadOne()
    {
        // arrange
        var context = new ReceiveContext
        {
            SentAt = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero)
        };

        // act
        context.Reset();

        // assert
        Assert.Null(context.SentAt);
    }
}
