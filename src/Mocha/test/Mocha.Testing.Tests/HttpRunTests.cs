using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Mocha.Transport.InMemory;

namespace Mocha.Testing.Tests;

public sealed class HttpRunTests
{
    private static readonly TestRunOptions s_causal = new() { Attribution = RunAttribution.Causal };

    [Fact]
    public async Task RunAsync_Should_CaptureWorkStartedByRequest_When_TestServerPreservesExecutionContext()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var app = await StartAsync(tracker, preserveExecutionContext: true, ct);
        using var client = app.GetTestClient();

        // act
        var run = await tracker.RunAsync(
            async () => (await client.PostAsync("/orders/8", null, ct)).EnsureSuccessStatusCode(),
            s_causal,
            ct);

        // assert
        Assert.Equal(new OrderAccepted(8), run.ShouldHaveConsumed<OrderAccepted>());
    }

    [Fact]
    public async Task RunAsync_Should_CaptureWorkStartedByRequest_When_IncludeMatchesTheRoot()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var app = await StartAsync(tracker, preserveExecutionContext: false, ct);
        using var client = app.GetTestClient();
        var options = s_causal with { Include = m => m.Message is OrderAccepted { Id: 9 } };

        // act
        var run = await tracker.RunAsync(
            async () => (await client.PostAsync("/orders/9", null, ct)).EnsureSuccessStatusCode(),
            options,
            ct);

        // assert
        Assert.Equal(new OrderAccepted(9), run.ShouldHaveConsumed<OrderAccepted>());
    }

    [Fact]
    public async Task RunAsync_Should_SeeNothing_When_CausalRunLosesExecutionContextAndNothingIsIncluded()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var app = await StartAsync(tracker, preserveExecutionContext: false, ct);
        using var client = app.GetTestClient();
        await using var session = tracker.BeginSession(TimeSpan.FromMinutes(1));

        // act
        var run = await tracker.RunAsync(
            async () => (await client.PostAsync("/orders/10", null, ct)).EnsureSuccessStatusCode(),
            s_causal,
            ct);
        await session.WaitForConsumedAsync<OrderAccepted>(cancellationToken: ct);

        // assert
        Assert.Empty(run.Timeline);
    }

    [Fact]
    public async Task RunAsync_Should_CaptureWorkStartedByRequest_When_ExecutionContextDoesNotFlow()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var app = await StartAsync(tracker, preserveExecutionContext: false, ct);
        using var client = app.GetTestClient();

        // act
        var run = await tracker.RunAsync(
            async () => (await client.PostAsync("/orders/11", null, ct)).EnsureSuccessStatusCode(),
            ct);

        // assert
        Assert.Equal(new OrderAccepted(11), run.ShouldHaveConsumed<OrderAccepted>());
        Assert.Throws<MessageTrackingException>(run.ShouldNotHavePublished<OrderAccepted>);
    }

    private static async Task<WebApplication> StartAsync(
        MessageTracker tracker,
        bool preserveExecutionContext,
        CancellationToken cancellationToken)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer(o => o.PreserveExecutionContext = preserveExecutionContext);
        builder.Services.AddMessageBus()
            .AddInMemory()
            .AddMessageTracking(tracker)
            .AddTestEventHandler<OrderAccepted>(_ => { });
        var app = builder.Build();
        app.MapPost("/orders/{id:int}", async (int id, IMessageBus bus, CancellationToken token) =>
        {
            await bus.PublishAsync(new OrderAccepted(id), token);
            return Results.Accepted();
        });
        await app.StartAsync(cancellationToken);
        return app;
    }

    public sealed record OrderAccepted(int Id);
}
