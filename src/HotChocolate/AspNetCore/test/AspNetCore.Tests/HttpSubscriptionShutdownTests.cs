using System.Runtime.CompilerServices;
using System.Text;
using HotChocolate.AspNetCore.Tests.Utilities;
using HotChocolate.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace HotChocolate.AspNetCore;

public class HttpSubscriptionShutdownTests(TestServerFactory serverFactory) : ServerTestBase(serverFactory)
{
    [Theory]
    [InlineData("text/event-stream")]
    [InlineData("application/graphql-response+jsonl")]
    [InlineData("application/jsonl")]
    public async Task Subscription_Should_End_When_ApplicationIsStopping(string accept)
    {
        // arrange
        var probe = new SubscriptionProbe();
        using var server = CreateServer(probe);
        var client = server.CreateClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        using var request = new HttpRequestMessage(HttpMethod.Post, "/graphql");
        request.Content = new StringContent(
            """{"query":"subscription { onEvent }"}""",
            Encoding.UTF8,
            "application/json");
        request.Headers.Add("Accept", accept);

        using var response = await client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            timeout.Token);
        await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
        await ReadUntilAsync(body, "first-event", timeout.Token);

        // act
        server.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();

        // assert
        // the subscription must be torn down promptly instead of being kept alive until
        // the host's shutdown timeout elapses.
        using var stopTimeout = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        stopTimeout.CancelAfter(TimeSpan.FromSeconds(5));

        var remainder = await ReadToEndAsync(body, stopTimeout.Token);
        await probe.SourceStreamCompleted.Task.WaitAsync(stopTimeout.Token);

        // the stream is cut like a dropped connection (as the WebSocket transport does) and
        // is not completed, so that clients resubscribe instead of considering it finished.
        Assert.DoesNotContain("event: complete", remainder, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Query_Should_Complete_When_ApplicationIsStopping()
    {
        // arrange
        var probe = new SubscriptionProbe();
        using var server = CreateServer(probe);
        var client = server.CreateClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var pending = client.PostAsync(
            "/graphql",
            new StringContent("""{"query":"{ gated }"}""", Encoding.UTF8, "application/json"),
            timeout.Token);
        await probe.GatedEntered.Task.WaitAsync(timeout.Token);

        // act
        server.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
        probe.Gate.SetResult();

        // assert
        // regular in-flight requests are still drained gracefully by the server.
        using var response = await pending;
        var result = await response.Content.ReadAsStringAsync(timeout.Token);
        Assert.Equal("""{"data":{"gated":"open"}}""", result);
    }

    private static async Task ReadUntilAsync(
        Stream stream,
        string expected,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        var text = new StringBuilder();

        while (!text.ToString().Contains(expected, StringComparison.Ordinal))
        {
            var read = await stream.ReadAsync(buffer, cancellationToken);

            if (read == 0)
            {
                throw new InvalidOperationException("The response ended before the first event arrived.");
            }

            text.Append(Encoding.UTF8.GetString(buffer, 0, read));
        }
    }

    private static async Task<string> ReadToEndAsync(
        Stream stream,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        var text = new StringBuilder();
        int read;

        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            text.Append(Encoding.UTF8.GetString(buffer, 0, read));
        }

        return text.ToString();
    }

    private TestServer CreateServer(SubscriptionProbe probe)
        => ServerFactory.Create(
            services => services
                .AddSingleton(probe)
                .AddRouting()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .AddSubscriptionType<Subscription>(),
            app => app
                .UseRouting()
                .UseEndpoints(endpoints => endpoints.MapGraphQL()));

    public sealed class Query
    {
        public async Task<string> GetGatedAsync([Service] SubscriptionProbe probe)
        {
            probe.GatedEntered.TrySetResult();
            await probe.Gate.Task;
            return "open";
        }
    }

    public sealed class Subscription
    {
        [Subscribe(With = nameof(StreamEventsAsync))]
        public string OnEvent([EventMessage] string message) => message;

        public async IAsyncEnumerable<string> StreamEventsAsync(
            [Service] SubscriptionProbe probe,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            try
            {
                yield return "first-event";
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            finally
            {
                probe.SourceStreamCompleted.TrySetResult();
            }
        }
    }

    public sealed class SubscriptionProbe
    {
        public TaskCompletionSource SourceStreamCompleted { get; } = Create();

        public TaskCompletionSource GatedEntered { get; } = Create();

        public TaskCompletionSource Gate { get; } = Create();

        private static TaskCompletionSource Create()
            => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
