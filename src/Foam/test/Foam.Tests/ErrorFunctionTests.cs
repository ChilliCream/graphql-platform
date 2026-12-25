using static Foam.Flow;

namespace Foam.Tests;

public sealed class ErrorFunctionTests
{
    [Fact]
    public void Error_Should_KeepThePayloadAndItsStaticType_When_TheErrorIsDeclared()
    {
        // arrange
        object payload = new Missing(42);

        // act
        var failure = Error(payload);

        // assert
        Assert.Same(payload, failure.Value);
        Assert.Equal(typeof(object), failure.Type);
    }

    [Fact]
    public void Error_Should_BeReadBackFromTheResult_When_TheResultIsAFailure()
    {
        // arrange
        var failure = Error(new Missing(42));
        Result<int> result = failure;

        // act
        var error = result.Error;

        // assert
        Assert.Equal(failure, error);
    }

    private sealed record Missing(int Id);
}
