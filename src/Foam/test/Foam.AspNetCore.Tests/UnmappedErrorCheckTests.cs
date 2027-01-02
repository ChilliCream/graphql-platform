using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
namespace Foam.AspNetCore.Tests;

public sealed class UnmappedErrorCheckTests
{
    private const string Docs =
        "See https://chillicream.com/docs/foam/diagnostics/foam931 or docs/diagnostics/foam931.md in the Foam package.";

    [Fact]
    public async Task StartAsync_Should_ThrowFOAM931_When_AnEndpointOfTheAppHasAnUnmappedError()
    {
        // arrange
        await using var app = TestApp.Create();
        app.MapGet("/products/{id:int}", (int id) => new GetProductById(id));

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(app));

        // assert
        Assert.False(app.Lifetime.ApplicationStarted.IsCancellationRequested);
        Assert.Equal("FOAM931", error.Data["foam.code"]);
        Assert.Equal(
            "[FOAM931] An endpoint has no response for an error of its step. "
                + "'GET /products/{id:int}' has no MapError for 'Foam.AspNetCore.Tests.ProductNotFound'. "
                + "Call 'MapError((ProductNotFound error) => ...)' on the app, the route group or the route. "
                + Docs,
            error.Message);
    }

    [Fact]
    public async Task StartAsync_Should_ThrowFOAM931_When_RoutingAndEndpointsAreAddedExplicitly()
    {
        // arrange
        await using var app = TestApp.Create();
        IApplicationBuilder pipeline = app;
        pipeline.UseRouting();
        pipeline.UseEndpoints(endpoints => endpoints.MapGet("/product", () => new GetProductById(1)));
        app.MapError((ProductChanged _) => TypedResults.Conflict());

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(app));

        // assert
        Assert.False(app.Lifetime.ApplicationStarted.IsCancellationRequested);
        Assert.Contains("'GET /product' has no MapError", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartAsync_Should_ThrowFOAM931_When_AGroupEndpointIsUnmappedAndTheAppMapsAnotherError()
    {
        // arrange
        await using var app = TestApp.Create();
        app.MapGroup("/group").MapGet("/product", () => new GetProductById(1));
        app.MapError((ProductChanged _) => TypedResults.Conflict());

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(app));

        // assert
        Assert.False(app.Lifetime.ApplicationStarted.IsCancellationRequested);
        Assert.Contains("'GET /group/product' has no MapError", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartAsync_Should_StopTheApplicationWithExitCodeOne_When_OnlyGroupsAreUsed()
    {
        // arrange
        using var log = new StartupLog();
        await using var app = TestApp.Create(services => services.AddLogging(builder => builder.AddProvider(log)));
        app.MapGroup("/group").MapGet("/product", () => new GetProductById(1));
        var original = Environment.ExitCode;

        try
        {
            // act
            await StartAsync(app);

            // assert
            Assert.True(app.Lifetime.ApplicationStarted.IsCancellationRequested);
            Assert.True(app.Lifetime.ApplicationStopping.IsCancellationRequested);
            Assert.Equal(1, Environment.ExitCode);
            var message = Assert.Single(log.CriticalMessages);
            Assert.StartsWith("[FOAM931]", message);
            Assert.Contains("'GET /group/product' has no MapError", message, StringComparison.Ordinal);
        }
        finally
        {
            Environment.ExitCode = original;
        }
    }

    [Fact]
    public async Task StartAsync_Should_NameBothEndpoints_When_TwoHaveUnmappedErrors()
    {
        // arrange
        await using var app = TestApp.Create();
        app.MapGet("/b/{id:int}", (int id) => new FindUnchangedProduct(id));
        app.MapDelete("/a/{id:int}", (int id) => new GetProductById(id));

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(app));

        // assert
        Assert.Equal(
            "[FOAM931] Endpoints have no response for errors of their steps. "
                + "'DELETE /a/{id:int}' has no MapError for 'Foam.AspNetCore.Tests.ProductNotFound'. "
                + "'GET /b/{id:int}' has no MapError for 'Foam.AspNetCore.Tests.ProductChanged' and 'Foam.AspNetCore.Tests.ProductNotFound'. "
                + "Call 'MapError((ProductNotFound error) => ...)' on the app, the route group or the route. "
                + Docs,
            error.Message);
    }

    [Fact]
    public async Task StartAsync_Should_Start_When_EveryErrorIsMapped()
    {
        // arrange
        await using var app = TestApp.Create();
        app.MapGet("/product", () => new FindUnchangedProduct(1))
            .MapError((ProductNotFound _) => TypedResults.NotFound())
            .MapError((ProductChanged _) => TypedResults.Conflict());
        app.MapGet("/ordinary", () => "ordinary");

        // act
        await StartAsync(app);

        // assert
        using var client = app.GetTestClient();
        Assert.Equal("ordinary", await client.GetStringAsync("/ordinary", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task StartAsync_Should_Start_When_TheStepHasNoErrors()
    {
        // arrange
        await using var app = TestApp.Create();
        app.MapGet("/", () => TextResponses.Echo("ok"));

        // act
        await StartAsync(app);

        // assert
        Assert.True(app.Lifetime.ApplicationStarted.IsCancellationRequested);
    }

    [Fact]
    public async Task StartAsync_Should_Start_When_ABaseTypeMappingCoversTheError()
    {
        // arrange
        await using var app = TestApp.Create();
        app.MapGet("/product", () => new GetProductById(1));
        app.MapError((ProductError _) => TypedResults.NotFound());

        // act
        await StartAsync(app);

        // assert
        Assert.True(app.Lifetime.ApplicationStarted.IsCancellationRequested);
    }

    [Fact]
    public async Task MapGet_Should_KeepTheApplicationRunning_When_AMappedEndpointIsAddedToAGroupAfterTheStart()
    {
        // arrange
        await using var app = TestApp.Create();
        var group = app.MapGroup("/products");
        app.MapGet("/ordinary", () => "ordinary");
        await StartAsync(app);
        var original = Environment.ExitCode;

        try
        {
            // act
            group
                .MapGet("/missing", () => new GetProductById(2))
                .MapError((ProductNotFound _) => TypedResults.NotFound());
            using var client = app.GetTestClient();
            using var response = await client.GetAsync("/products/missing", TestContext.Current.CancellationToken);

            // assert
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.False(app.Lifetime.ApplicationStopping.IsCancellationRequested);
            Assert.Equal(original, Environment.ExitCode);
        }
        finally
        {
            Environment.ExitCode = original;
        }
    }

    [Fact]
    public async Task MapError_Should_UseTheAppMapping_When_AStartupFilterAddsTheRoute()
    {
        // arrange
        await using var app = TestApp.Create(services =>
            services.AddSingleton<IStartupFilter, ProductEndpointsStartupFilter>()
        );
        app.MapError((ProductNotFound _) => TypedResults.Conflict());
        var original = Environment.ExitCode;

        try
        {
            // act
            await StartAsync(app);
            using var client = app.GetTestClient();
            using var response = await client.GetAsync("/product", TestContext.Current.CancellationToken);

            // assert
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.False(app.Lifetime.ApplicationStopping.IsCancellationRequested);
            Assert.Equal(original, Environment.ExitCode);
        }
        finally
        {
            Environment.ExitCode = original;
        }
    }

    private static Task StartAsync(WebApplication app) => app.StartAsync(TestContext.Current.CancellationToken);
}
