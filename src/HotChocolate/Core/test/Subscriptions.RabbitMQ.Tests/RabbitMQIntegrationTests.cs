using CookieCrumble.Resources;
using HotChocolate.Execution;
using HotChocolate.Execution.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Subscriptions.RabbitMQ;

public sealed class RabbitMQIntegrationTests
    : SubscriptionIntegrationTestBase, IClassFixture<RabbitMQResource>
{
    private readonly RabbitMQResource _rabbitMQResource;

    public RabbitMQIntegrationTests(RabbitMQResource rabbitMQResource, ITestOutputHelper output) : base(output)
    {
        _rabbitMQResource = rabbitMQResource;
    }

    [Fact]
    public override Task Subscribe_Infer_Topic()
        => base.Subscribe_Infer_Topic();

    [Fact]
    public override Task Subscribe_Static_Topic()
        => base.Subscribe_Static_Topic();

    [Fact]
    public override Task Subscribe_Topic_With_Arguments()
        => base.Subscribe_Topic_With_Arguments();

    [Fact]
    public override Task Subscribe_Topic_With_Arguments_2_Subscriber()
        => base.Subscribe_Topic_With_Arguments_2_Subscriber();

    [Fact]
    public override Task Subscribe_Topic_With_Arguments_2_Topics()
        => base.Subscribe_Topic_With_Arguments_2_Topics();

    [Fact]
    public override Task Subscribe_Topic_With_2_Arguments()
        => base.Subscribe_Topic_With_2_Arguments();

    [Fact]
    public override Task Subscribe_And_Complete_Topic()
        => base.Subscribe_And_Complete_Topic();

    [Fact]
    public override Task Subscribe_And_Complete_Topic_With_ValueTypeMessage()
        => base.Subscribe_And_Complete_Topic_With_ValueTypeMessage();

    [Fact]
    public async Task Send_Should_NotBreakActiveSubscriptions_When_TopicHasNoSubscribers()
    {
        // arrange
        using var cts = new CancellationTokenSource(Timeout);
        await using var services = CreateServer<Subscription3>();
        var sender = services.GetRequiredService<ITopicEventSender>();
        var activeArg = $"a_{Guid.NewGuid():N}";
        var unsubscribedTopic = $"OnMessage_unsubscribed_{Guid.NewGuid():N}";

        var result = await services.ExecuteRequestAsync(
            $$"""subscription { onMessage(arg: "{{activeArg}}") }""",
            cancellationToken: cts.Token);

        await using var responseStream = result.ExpectResponseStream();
        var results = responseStream.ReadResultsAsync().ConfigureAwait(false);

        // act
        await sender.SendAsync(unsubscribedTopic, "ignored", cts.Token);
        await sender.SendAsync($"OnMessage_{activeArg}", "abc", cts.Token);
        await sender.CompleteAsync($"OnMessage_{activeArg}");

        // assert
        var snapshot = new Snapshot();

        await foreach (var response in results.WithCancellation(cts.Token).ConfigureAwait(false))
        {
            snapshot.Add(response);
        }

        snapshot.MatchInline(
            """
            {
              "data": {
                "onMessage": "abc"
              }
            }
            """);
    }

    protected override void ConfigurePubSub(IRequestExecutorBuilder graphqlBuilder)
    {
        // register services
        graphqlBuilder.Services.AddLogging();

        // register subscription provider
        graphqlBuilder.AddRabbitMQSubscriptions(new()
        {
            HostName = _rabbitMQResource.Hostname,
            Port = _rabbitMQResource.Port
        });
    }
}
