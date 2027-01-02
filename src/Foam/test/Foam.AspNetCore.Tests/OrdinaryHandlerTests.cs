using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;

namespace Foam.AspNetCore.Tests;

/// <summary>
/// Maps each handler twice, with the extension method and with the method of ASP.NET Core itself, and compares.
/// </summary>
public sealed class OrdinaryHandlerTests
{
    [Theory]
    [InlineData("/value?id=1", "200 application/json; charset=utf-8 {\"id\":1,\"name\":\"Desk\"}")]
    [InlineData("/string", "200 text/plain; charset=utf-8 text")]
    [InlineData("/result?id=1", "200 application/json; charset=utf-8 1")]
    [InlineData("/result", "404  ")]
    [InlineData("/results?id=1", "200 application/json; charset=utf-8 1")]
    [InlineData("/results", "404  ")]
    [InlineData("/context", "200  context")]
    [InlineData("/async-context", "200  context")]
    [InlineData("/async?id=1", "200 application/json; charset=utf-8 1")]
    [InlineData("/async-string", "200 text/plain; charset=utf-8 text")]
    [InlineData("/void", "200  ")]
    [InlineData("/default", "200 application/json; charset=utf-8 3")]
    [InlineData("/group?id=1", "200 application/json; charset=utf-8 1")]
    [InlineData("/async-group", "200 text/plain; charset=utf-8 text")]
    [InlineData("/context-group", "200  context")]
    [InlineData("/delegate", "200 text/plain; charset=utf-8 text")]
    public async Task MapGet_Should_AnswerAsWithoutThePackage_When_TheHandlerReturnsNoStep(string path, string expected)
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
        {
            MapWithExtensionMethods(app.MapGroup("/package"));
            MapWithAspNetCore(app.MapGroup("/plain"));
        });

        // act
        var withPackage = await DescribeAsync(app, HttpMethod.Get, "/package" + path);
        var withoutPackage = await DescribeAsync(app, HttpMethod.Get, "/plain" + path);

        // assert
        Assert.Equal(expected, withPackage);
        Assert.Equal(withoutPackage, withPackage);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task Map_Should_AnswerAsWithoutThePackage_When_TheHandlerReturnsNoStep(string method)
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
        {
            app.MapGet("/value", (int id) => id);
            app.MapPost("/value", (int id) => id);
            app.MapPut("/value", (int id) => id);
            app.MapPatch("/value", (int id) => id);
            app.MapDelete("/value", (int id) => id);
            app.MapGet("/context", (HttpContext context) => context.Response.WriteAsync("context"));
            app.MapPost("/context", (HttpContext context) => context.Response.WriteAsync("context"));
            app.MapPut("/context", (HttpContext context) => context.Response.WriteAsync("context"));
            app.MapPatch("/context", (HttpContext context) => context.Response.WriteAsync("context"));
            app.MapDelete("/context", (HttpContext context) => context.Response.WriteAsync("context"));
        });

        // act
        var value = await DescribeAsync(app, new HttpMethod(method), "/value?id=1");
        var context = await DescribeAsync(app, new HttpMethod(method), "/context");

        // assert
        Assert.Equal("200 application/json; charset=utf-8 1", value);
        Assert.Equal("200  context", context);
    }

    [Fact]
    public async Task MapGet_Should_ThrowTheExceptionOfTheHandler_When_TheHandlerOnlyThrows()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
            app.MapGet("/", (int? id) => { throw new NotSupportedException("Handler."); })
        );

        // act
        var exception = await Assert.ThrowsAsync<NotSupportedException>(() => DescribeAsync(app, HttpMethod.Get, "/"));

        // assert
        Assert.Equal("Handler.", exception.Message);
    }

    private static void MapWithExtensionMethods(RouteGroupBuilder group)
    {
        Delegate handler = () => "text";
        group.MapGet("/value", (int id) => new Product(id, "Desk"));
        group.MapGet("/string", () => "text");
        group.MapGet("/result", (int? id) => id is null ? Results.NotFound() : Results.Ok(id));
        group.MapGet(
            "/results",
            Results<Ok<int>, NotFound> (int? id) => id is null ? TypedResults.NotFound() : TypedResults.Ok(id.Value));
        group.MapGet("/context", (HttpContext context) => context.Response.WriteAsync("context"));
        group.MapGet("/async-context", async (HttpContext context) => await context.Response.WriteAsync("context"));
        group.MapGet("/async", async (int id, CancellationToken _) => await Task.FromResult(id));
        group.MapGet("/async-string", async () => await Task.FromResult("text"));
        group.MapGet("/void", () => { });
        group.MapGet("/default", (int id = 3) => id);
        group.MapGet("/group", GetId);
        group.MapGet("/async-group", GetTextAsync);
        group.MapGet("/context-group", WriteContextAsync);
        group.MapGet("/delegate", handler);
    }

    private static void MapWithAspNetCore(RouteGroupBuilder group)
    {
        Delegate handler = () => "text";
        EndpointRouteBuilderExtensions.MapGet(group, "/value", (int id) => new Product(id, "Desk"));
        EndpointRouteBuilderExtensions.MapGet(group, "/string", () => "text");
        EndpointRouteBuilderExtensions.MapGet(
            group,
            "/result",
            (int? id) => id is null ? Results.NotFound() : Results.Ok(id));
        EndpointRouteBuilderExtensions.MapGet(
            group,
            "/results",
            Results<Ok<int>, NotFound> (int? id) => id is null ? TypedResults.NotFound() : TypedResults.Ok(id.Value));
        EndpointRouteBuilderExtensions.MapGet(
            group,
            "/context",
            (HttpContext context) => context.Response.WriteAsync("context"));
        EndpointRouteBuilderExtensions.MapGet(
            group,
            "/async-context",
            async (HttpContext context) => await context.Response.WriteAsync("context"));
        EndpointRouteBuilderExtensions.MapGet(
            group,
            "/async",
            async (int id, CancellationToken _) => await Task.FromResult(id));
        EndpointRouteBuilderExtensions.MapGet(group, "/async-string", async () => await Task.FromResult("text"));
        EndpointRouteBuilderExtensions.MapGet(group, "/void", () => { });
        EndpointRouteBuilderExtensions.MapGet(group, "/default", (int id = 3) => id);
        EndpointRouteBuilderExtensions.MapGet(group, "/group", GetId);
        EndpointRouteBuilderExtensions.MapGet(group, "/async-group", GetTextAsync);
        EndpointRouteBuilderExtensions.MapGet(group, "/context-group", WriteContextAsync);
        EndpointRouteBuilderExtensions.MapGet(group, "/delegate", handler);
    }

    private static int GetId(int id) => id;

    private static Task<string> GetTextAsync() => Task.FromResult("text");

    private static Task WriteContextAsync(HttpContext context) => context.Response.WriteAsync("context");

    private static async Task<string> DescribeAsync(WebApplication app, HttpMethod method, string path)
    {
        using var request = new HttpRequestMessage(method, path);
        using var response = await app.GetTestClient().SendAsync(request, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return $"{(int)response.StatusCode} {response.Content.Headers.ContentType} {body}";
    }
}
