using static Foam.Flow;

namespace Foam.Tests;

public sealed class ResultTests
{
    [Fact]
    public void Convert_Should_RejectAnUninitializedFailure_When_CreatingAResult()
    {
        // arrange
        var failure = default(Failure);

        // act
        var error = Assert.Throws<InvalidOperationException>(() => (Result<int>)failure);

        // assert
        Assert.Equal("FOAM901", error.Data["foam.code"]);
    }

    [Fact]
    public void RunAsync_Should_RejectAnUninitializedResult_When_RunDirectly()
    {
        // arrange
        var result = default(Result<int>);

        // act
        var error = Record.Exception(() => { _ = result.RunAsync(default); });

        // assert
        Assert.Equal("FOAM901", Assert.IsType<InvalidOperationException>(error).Data["foam.code"]);
    }

    [Fact]
    public async Task RunAsync_Should_ReturnTheCompletedValue_When_RunDirectlyWithACanceledToken()
    {
        // arrange
        var result = Ok<string?>(null);
        var context = StepRuntime.Default.CreateContext(cancellationToken: new CancellationToken(true));

        // act
        var completed = await result.RunAsync(context);

        // assert
        Assert.True(completed.IsOk);
        Assert.Null(completed.Value);
    }
}
