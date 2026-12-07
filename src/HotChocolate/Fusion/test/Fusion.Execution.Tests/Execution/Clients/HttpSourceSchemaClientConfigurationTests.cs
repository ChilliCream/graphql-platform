using System.Net.Http.Headers;

namespace HotChocolate.Fusion.Execution.Clients;

public sealed class HttpSourceSchemaClientConfigurationTests
{
    private static readonly Uri s_baseAddress = new("http://localhost:5000/graphql");

    [Fact]
    public void Constructor_Should_UseDefaultSubscriptionReadTimeout_When_NotSpecified()
    {
        // act
        var configuration = new HttpSourceSchemaClientConfiguration("A", s_baseAddress);

        // assert
        Assert.Equal(TimeSpan.FromSeconds(60), configuration.SubscriptionReadTimeout);
    }

    [Fact]
    public void Constructor_Should_AcceptInfiniteTimeSpan_When_SubscriptionReadTimeoutIsDisabled()
    {
        // act
        var configuration = new HttpSourceSchemaClientConfiguration(
            "A",
            s_baseAddress,
            subscriptionReadTimeout: Timeout.InfiniteTimeSpan);

        // assert
        Assert.Equal(Timeout.InfiniteTimeSpan, configuration.SubscriptionReadTimeout);
    }

    [Fact]
    public void SubscriptionAcceptHeaderValue_Should_EndWithGraphQLResponseJson_When_Default()
    {
        // act
        var configuration = new HttpSourceSchemaClientConfiguration("A", s_baseAddress);

        // assert
        Assert.Equal(
            "application/jsonl; charset=utf-8, "
            + "text/event-stream; charset=utf-8, "
            + "application/graphql-response+json; charset=utf-8",
            configuration.SubscriptionAcceptHeaderValue);
    }

    [Fact]
    public void SubscriptionAcceptHeaderValue_Should_EndWithGraphQLResponseJson_When_ValuesAreConfigured()
    {
        // act
        var configuration = new HttpSourceSchemaClientConfiguration(
            "A",
            s_baseAddress,
            subscriptionAcceptHeaderValues:
            [
                new MediaTypeWithQualityHeaderValue("text/event-stream")
            ]);

        // assert
        Assert.Equal(
            "text/event-stream, application/graphql-response+json; charset=utf-8",
            configuration.SubscriptionAcceptHeaderValue);
    }

    [Fact]
    public void SubscriptionAcceptHeaderValue_Should_NotDuplicate_When_ConfiguredValuesNameIt()
    {
        // act
        var configuration = new HttpSourceSchemaClientConfiguration(
            "A",
            s_baseAddress,
            subscriptionAcceptHeaderValues:
            [
                new MediaTypeWithQualityHeaderValue("application/graphql-response+json"),
                new MediaTypeWithQualityHeaderValue("text/event-stream")
            ]);

        // assert
        Assert.Equal(
            "application/graphql-response+json, text/event-stream",
            configuration.SubscriptionAcceptHeaderValue);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-10_000_000L)]
    [InlineData(long.MaxValue)]
    public void Constructor_Should_ThrowArgumentOutOfRangeException_When_SubscriptionReadTimeoutIsOutOfRange(
        long ticks)
    {
        // act
        var exception = Record.Exception(
            () => new HttpSourceSchemaClientConfiguration(
                "A",
                s_baseAddress,
                subscriptionReadTimeout: TimeSpan.FromTicks(ticks)));

        // assert
        var argumentException = Assert.IsType<ArgumentOutOfRangeException>(exception);
        Assert.Equal("subscriptionReadTimeout", argumentException.ParamName);
    }
}
