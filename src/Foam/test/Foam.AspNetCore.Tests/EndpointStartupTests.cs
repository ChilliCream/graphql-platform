using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
namespace Foam.AspNetCore.Tests;

public sealed class EndpointStartupTests
{
    [Fact]
    public async Task LinkGenerator_Should_BuildOrdinaryEndpointsAgain_When_ResolvingANamedRoute()
    {
        // arrange
        var builds = 0;
        await using var app = await TestApp.StartAsync(app =>
            app.MapGet("/ordinary", () => "ordinary").WithName("ordinary").Add(_ => builds++)
        );
        using var client = app.GetTestClient();
        var body = await client.GetStringAsync("/ordinary", TestContext.Current.CancellationToken);
        var buildsAfterRequest = builds;

        // act
        var link = app.Services.GetRequiredService<LinkGenerator>().GetPathByName("ordinary", values: null);

        // assert
        Assert.Equal("ordinary", body);
        Assert.Equal("/ordinary", link);
        Assert.Equal(1, buildsAfterRequest);
        Assert.Equal(2, builds);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task MapGet_Should_BuildOrdinaryEndpointsOnce_When_NoStepCanFail(bool withStep, bool withMapping)
    {
        // arrange
        var builds = 0;
        await using var app = await TestApp.StartAsync(app =>
        {
            app.MapGet("/ordinary", () => "ordinary").Add(_ => builds++);
            if (withMapping)
            {
                app.MapError((ProductNotFound _) => TypedResults.NotFound());
            }

            if (withStep)
            {
                app.MapGet("/step", () => TextResponses.Echo("step"));
            }
        });
        using var client = app.GetTestClient();

        // act
        var body = await client.GetStringAsync("/ordinary", TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("ordinary", body);
        Assert.Equal(1, builds);
    }

    [Fact]
    public async Task MapError_Should_ReuseTheServiceEndpoints_When_GeneratingANamedLink()
    {
        // arrange
        var builds = 0;
        await using var app = await TestApp.StartAsync(app =>
        {
            app.MapGet("/ordinary", () => "ordinary").WithName("ordinary").Add(_ => builds++);
            app.MapGet("/step", () => new RejectValue<string>("label"));
            app.MapError((ProductNotFound _) => TypedResults.NotFound());
        });
        using var client = app.GetTestClient();
        var buildsAtStartup = builds;
        var body = await client.GetStringAsync("/ordinary", TestContext.Current.CancellationToken);

        // act
        var link = app.Services.GetRequiredService<LinkGenerator>().GetPathByName("ordinary", values: null);

        // assert
        Assert.Equal("ordinary", body);
        Assert.Equal("/ordinary", link);
        Assert.Equal(1, buildsAtStartup);
        Assert.Equal(2, builds);
    }

    [Fact]
    public async Task MapError_Should_ReuseTheServiceEndpoints_When_ReadingAnOpenApiDocument()
    {
        // arrange
        var builds = 0;
        await using var app = await TestApp.StartAsync(
            app =>
            {
                app.MapOpenApi();
                app.MapGet("/ordinary", () => "ordinary").Add(_ => builds++);
                app.MapGet("/step", () => new RejectValue<string>("label"));
                app.MapError((ProductNotFound _) => TypedResults.NotFound());
            },
            services => services.AddOpenApi());
        var buildsAtStartup = builds;
        using var client = app.GetTestClient();
        var cancellationToken = TestContext.Current.CancellationToken;
        var body = await client.GetStringAsync("/ordinary", cancellationToken);
        var buildsAfterRequest = builds;

        // act
        var document = await client.GetStringAsync("/openapi/v1.json", cancellationToken);

        // assert
        Assert.Equal("ordinary", body);
        Assert.Contains("\"/step\"", document, StringComparison.Ordinal);
        Assert.Equal(1, buildsAtStartup);
        Assert.Equal(2, buildsAfterRequest);
        Assert.Equal(2, builds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MapGet_Should_KeepRepliesAndMiddlewareOrder_When_AFoamEndpointIsMapped(bool explicitRouting)
    {
        // arrange
        var cancellationToken = TestContext.Current.CancellationToken;
        var withoutStep = new List<string>();
        var withStep = new List<string>();
        await using var ordinary = await TestApp.StartAsync(app => Configure(app, withoutStep, false));
        await using var foam = await TestApp.StartAsync(app => Configure(app, withStep, true));
        using var ordinaryClient = ordinary.GetTestClient();
        using var foamClient = foam.GetTestClient();

        // act
        using var ordinaryResponse = await ordinaryClient.GetAsync("/ordinary", cancellationToken);
        using var foamResponse = await foamClient.GetAsync("/ordinary", cancellationToken);
        using var ordinaryOther = await ordinaryClient.GetAsync("/other", cancellationToken);
        using var foamOther = await foamClient.GetAsync("/other", cancellationToken);

        // assert
        Assert.Equal("ordinary metadata", await ordinaryResponse.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(
            await ordinaryResponse.Content.ReadAsStringAsync(cancellationToken),
            await foamResponse.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(ordinaryResponse.StatusCode, foamResponse.StatusCode);
        Assert.Equal(ordinaryOther.StatusCode, foamOther.StatusCode);
        Assert.Equal(
            await ordinaryOther.Content.ReadAsStringAsync(cancellationToken),
            await foamOther.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(withoutStep, withStep);
        Assert.Equal(
            [
                "before in",
                "between in",
                "after in",
                "after out",
                "between out",
                "before out",
                "before in",
                "between in",
                "after in",
                "after out",
                "between out",
                "before out"
            ],
            withStep);

        void Configure(WebApplication app, List<string> calls, bool step)
        {
            if (explicitRouting)
            {
                app.UseRouting();
            }

            Trace(app, calls, "before");
            app.MapGet("/ordinary", (HttpContext context) => context.GetEndpoint()!.Metadata.GetMetadata<string>()!)
                .Add(static endpoint => endpoint.Metadata.Add("ordinary metadata"));
            Trace(app, calls, "between");
            if (step)
            {
                app.MapGet("/other", () => new RejectValue<string>("label"))
                    .MapError((ProductNotFound _) => TypedResults.NotFound());
            }
            else
            {
                app.MapGet("/other", () => TypedResults.NotFound());
            }

            Trace(app, calls, "after");
            if (explicitRouting)
            {
                app.UseEndpoints(_ => { });
            }
        }
    }

    private static void Trace(WebApplication app, List<string> calls, string name)
        => app.Use(
            async (context, next) =>
            {
                calls.Add(name + " in");
                await next(context);
                calls.Add(name + " out");
            });
}
