using System.Security.Cryptography;
using CookieCrumble.Resources;
using HotChocolate.Execution;
using HotChocolate.Execution.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace HotChocolate.Subscriptions.Redis;

public sealed class RedisIntegrationTests : SubscriptionIntegrationTestBase
{
    // Redis channel names are the hex MD5 of the topic name.
    private static readonly string s_onMessageChannel =
        Convert.ToHexString(MD5.HashData("OnMessage"u8));

    private readonly RedisResource _redisResource;

    public RedisIntegrationTests(RedisResource redisResource, ITestOutputHelper output)
        : base(output)
    {
        _redisResource = redisResource;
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
    public async Task Unsubscribe_Should_RemoveChannel()
    {
        using var cts = new CancellationTokenSource(Timeout);
        await using var services = CreateServer<Subscription>();

        var result = await services.ExecuteRequestAsync(
            "subscription { onMessage }",
            cancellationToken: cts.Token);

        var activeChannelsAfterSubscribe = await GetActiveChannelsAsync();

        await result.DisposeAsync();

        var activeChannelsAfterUnsubscribe =
            WaitForChannelRemoval(cts, activeChannelsAfterSubscribe.Length, GetActiveChannelsAsync);
        Assert.True(activeChannelsAfterSubscribe.Length > activeChannelsAfterUnsubscribe);
    }

    public static int WaitForChannelRemoval(
        CancellationTokenSource cts,
        int currentlyActiveChannels,
        Func<Task<RedisResult[]>> getActiveChannelsAsync)
    {
        var activeChannelsAfterUnsubscribe = 0;
        var channelRemovedEvent = new ManualResetEventSlim(false);

        _ = Task.Run(async () =>
        {
            while (!cts.Token.IsCancellationRequested)
            {
                var activeChannels = await getActiveChannelsAsync();
                if (activeChannels.Length < currentlyActiveChannels)
                {
                    activeChannelsAfterUnsubscribe = activeChannels.Length;
                    channelRemovedEvent.Set();
                    break;
                }

                await Task.Delay(100, cts.Token);
            }
        }, cts.Token);

        channelRemovedEvent.Wait(cts.Token);
        return activeChannelsAfterUnsubscribe;
    }

    private async Task<RedisResult[]> GetActiveChannelsAsync()
    {
        var database = _redisResource.GetConnection().GetDatabase();
        var channels = await database.ExecuteAsync("PUBSUB", "CHANNELS", s_onMessageChannel);

        return (RedisResult[])channels!;
    }

    protected override void ConfigurePubSub(IRequestExecutorBuilder graphqlBuilder)
        => graphqlBuilder.AddRedisSubscriptions(_ => _redisResource.GetConnection());
}
