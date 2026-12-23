using HotChocolate.Resolvers;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Execution.Processing;

public class SubscriptionExecutorTests
{
    [Fact]
    public async Task ExecuteAsync_Should_ApplyErrorFilter_When_SubscribeResolverThrowsGraphQLException()
    {
        // arrange
        var filterCalls = 0;
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(d => d.Field("foo").Resolve("bar"))
            .AddSubscriptionType(
                d => d.Field("onMessage")
                    .Type<StringType>()
                    .Resolve(ctx => ctx.GetEventMessage<string>())
                    .Subscribe(
                        IEnumerable<string> (IResolverContext _)
                            => throw new GraphQLException("The subscription was rejected.")))
            .AddErrorFilter(
                error =>
                {
                    filterCalls++;
                    return error.WithCode("FILTERED");
                })
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        await using var result = await executor.ExecuteAsync(
            "subscription { onMessage }",
            TestContext.Current.CancellationToken);

        // assert
        result.ExpectOperationResult().MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The subscription was rejected.",
                  "extensions": {
                    "code": "FILTERED"
                  }
                }
              ]
            }
            """);
        Assert.Equal(1, filterCalls);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ReturnEachError_When_SubscribeResolverThrowsAggregateError()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(d => d.Field("foo").Resolve("bar"))
            .AddSubscriptionType(
                d => d.Field("onMessage")
                    .Type<StringType>()
                    .Resolve(ctx => ctx.GetEventMessage<string>())
                    .Subscribe(
                        IEnumerable<string> (IResolverContext _) => throw new GraphQLException(
                            new AggregateError(
                                ErrorBuilder.New().SetMessage("The first error.").Build(),
                                ErrorBuilder.New().SetMessage("The second error.").Build()))))
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        await using var result = await executor.ExecuteAsync(
            "subscription { onMessage }",
            TestContext.Current.CancellationToken);

        // assert
        result.ExpectOperationResult().MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The first error."
                },
                {
                  "message": "The second error."
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ReturnErrorWithoutPath_When_SubscribeResolverReportsError()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(d => d.Field("foo").Resolve("bar"))
            .AddSubscriptionType(
                d => d.Field("onMessage")
                    .Type<StringType>()
                    .Resolve(ctx => ctx.GetEventMessage<string>())
                    .Subscribe(
                        IEnumerable<string> (IResolverContext context) =>
                        {
                            context.ReportError("The subscription was rejected.");
                            return [];
                        }))
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        await using var result = await executor.ExecuteAsync(
            "subscription { onMessage }",
            TestContext.Current.CancellationToken);

        // assert
        result.ExpectOperationResult().MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The subscription was rejected."
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ReturnErrorWithoutPath_When_ArgumentCoercionFails()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(d => d.Field("foo").Resolve("bar"))
            .AddSubscriptionType(
                d => d.Field("onMessage")
                    .Argument("id", a => a.Type<NonNullType<UuidType>>())
                    .Type<StringType>()
                    .Resolve(ctx => ctx.GetEventMessage<string>())
                    .Subscribe(IEnumerable<string> (IResolverContext _) => []))
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        await using var result = await executor.ExecuteAsync(
            """subscription { onMessage(id: "not-a-uuid") }""",
            TestContext.Current.CancellationToken);

        // assert
        result.ExpectOperationResult().MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "'UUID' cannot coerce the given literal of type 'StringValue' to a runtime value.",
                  "extensions": {
                    "inputPath": [
                      "id"
                    ],
                    "coordinate": "Subscription.onMessage(id:)",
                    "fieldType": "UUID"
                  }
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task ExecuteAsync_Should_KeepErrorPath_When_SubscribeResolverThrowsErrorWithPath()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(d => d.Field("foo").Resolve("bar"))
            .AddSubscriptionType(
                d => d.Field("onMessage")
                    .Type<StringType>()
                    .Resolve(ctx => ctx.GetEventMessage<string>())
                    .Subscribe(
                        IEnumerable<string> (IResolverContext _) => throw new GraphQLException(
                            ErrorBuilder.New()
                                .SetMessage("The subscription was rejected.")
                                .SetPath(Path.Root.Append("onMessage"))
                                .Build())))
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        await using var result = await executor.ExecuteAsync(
            "subscription { onMessage }",
            TestContext.Current.CancellationToken);

        // assert
        result.ExpectOperationResult().MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The subscription was rejected.",
                  "path": [
                    "onMessage"
                  ]
                }
              ]
            }
            """);
    }
}
