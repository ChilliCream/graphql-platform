using System.Net;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using static Foam.AspNetCore.Tests.Steps;

namespace Foam.AspNetCore.Tests;

public sealed class CookieAuthenticationTests
{
    [Theory]
    [InlineData("record", HttpStatusCode.Unauthorized)]
    [InlineData("text", HttpStatusCode.Redirect)]
    [InlineData("result", HttpStatusCode.Redirect)]
    [InlineData("unit", HttpStatusCode.Unauthorized)]
    public async Task Challenge_Should_MatchAnOrdinaryHandler_When_ARequestHasNoCookie(
        string endpoint,
        HttpStatusCode expected)
    {
        // arrange
        await using var app = await TestApp.StartAsync(
            app =>
            {
                var ordinary = app.MapGroup("/ordinary").RequireAuthorization();
                ordinary.MapGet("/record", () => new Product(1, "Desk"));
                ordinary.MapGet("/text", () => "label");
                ordinary.MapGet("/result", IResult () => TypedResults.Accepted("/products/1"));
                ordinary.MapGet("/unit", () => TypedResults.NoContent());

                var steps = app.MapGroup("/step").RequireAuthorization();
                steps.MapGet("/record", () => SaveProduct(new Product(1, "Desk")));
                steps.MapGet("/text", () => Echo("label"));
                steps.MapGet("/result", () => AcceptProduct(1));
                steps.MapGet("/unit", () => DeleteProduct(1));
            },
            services =>
            {
                services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie();
                services.AddAuthorization();
                services.AddSingleton<RunCounter>();
            });
        using var client = app.GetTestClient();
        var cancellationToken = TestContext.Current.CancellationToken;

        // act
        using var ordinaryResponse = await client.GetAsync($"/ordinary/{endpoint}", cancellationToken);
        using var stepResponse = await client.GetAsync($"/step/{endpoint}", cancellationToken);

        // assert
        Assert.Equal(expected, ordinaryResponse.StatusCode);
        Assert.Equal(ordinaryResponse.StatusCode, stepResponse.StatusCode);
        Assert.Equal(ordinaryResponse.Headers.Location?.AbsolutePath, stepResponse.Headers.Location?.AbsolutePath);
    }
}
