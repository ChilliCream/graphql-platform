using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
namespace Foam.AspNetCore.Tests;

public sealed class StepEndpointOverloadTests
{
    public static TheoryData<string, int> Overloads { get; } = CreateOverloads();

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Map_Should_RunTheStep_When_TheHandlerHasUpToEightParameters(string method, int count)
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
        {
            MapGet(app);
            MapPost(app);
            MapPut(app);
            MapPatch(app);
            MapDelete(app);
        });
        using var request = new HttpRequestMessage(new HttpMethod(method), $"/{count}?a=1&b=2&c=3&d=4&e=5&f=6&g=7&h=8");

        // act
        using var response = await app.GetTestClient().SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(
            $"{method} {"12345678"[..count]}",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private static void MapGet(WebApplication app)
    {
        app.MapGet("/0", () => TextResponses.Echo("GET "));
        app.MapGet("/1", (int a) => TextResponses.Echo($"GET {a}"));
        app.MapGet("/2", (int a, int b) => TextResponses.Echo($"GET {a}{b}"));
        app.MapGet("/3", (int a, int b, int c) => TextResponses.Echo($"GET {a}{b}{c}"));
        app.MapGet("/4", (int a, int b, int c, int d) => TextResponses.Echo($"GET {a}{b}{c}{d}"));
        app.MapGet("/5", (int a, int b, int c, int d, int e) => TextResponses.Echo($"GET {a}{b}{c}{d}{e}"));
        app.MapGet("/6", (int a, int b, int c, int d, int e, int f) => TextResponses.Echo($"GET {a}{b}{c}{d}{e}{f}"));
        app.MapGet(
            "/7",
            (int a, int b, int c, int d, int e, int f, int g) => TextResponses.Echo($"GET {a}{b}{c}{d}{e}{f}{g}"));
        app.MapGet(
            "/8",
            (int a, int b, int c, int d, int e, int f, int g, int h) =>
                TextResponses.Echo($"GET {a}{b}{c}{d}{e}{f}{g}{h}"));
    }

    private static void MapPost(WebApplication app)
    {
        app.MapPost("/0", () => TextResponses.Echo("POST "));
        app.MapPost("/1", (int a) => TextResponses.Echo($"POST {a}"));
        app.MapPost("/2", (int a, int b) => TextResponses.Echo($"POST {a}{b}"));
        app.MapPost("/3", (int a, int b, int c) => TextResponses.Echo($"POST {a}{b}{c}"));
        app.MapPost("/4", (int a, int b, int c, int d) => TextResponses.Echo($"POST {a}{b}{c}{d}"));
        app.MapPost("/5", (int a, int b, int c, int d, int e) => TextResponses.Echo($"POST {a}{b}{c}{d}{e}"));
        app.MapPost("/6", (int a, int b, int c, int d, int e, int f) => TextResponses.Echo($"POST {a}{b}{c}{d}{e}{f}"));
        app.MapPost(
            "/7",
            (int a, int b, int c, int d, int e, int f, int g) => TextResponses.Echo($"POST {a}{b}{c}{d}{e}{f}{g}"));
        app.MapPost(
            "/8",
            (int a, int b, int c, int d, int e, int f, int g, int h) =>
                TextResponses.Echo($"POST {a}{b}{c}{d}{e}{f}{g}{h}"));
    }

    private static void MapPut(WebApplication app)
    {
        app.MapPut("/0", () => TextResponses.Echo("PUT "));
        app.MapPut("/1", (int a) => TextResponses.Echo($"PUT {a}"));
        app.MapPut("/2", (int a, int b) => TextResponses.Echo($"PUT {a}{b}"));
        app.MapPut("/3", (int a, int b, int c) => TextResponses.Echo($"PUT {a}{b}{c}"));
        app.MapPut("/4", (int a, int b, int c, int d) => TextResponses.Echo($"PUT {a}{b}{c}{d}"));
        app.MapPut("/5", (int a, int b, int c, int d, int e) => TextResponses.Echo($"PUT {a}{b}{c}{d}{e}"));
        app.MapPut("/6", (int a, int b, int c, int d, int e, int f) => TextResponses.Echo($"PUT {a}{b}{c}{d}{e}{f}"));
        app.MapPut(
            "/7",
            (int a, int b, int c, int d, int e, int f, int g) => TextResponses.Echo($"PUT {a}{b}{c}{d}{e}{f}{g}"));
        app.MapPut(
            "/8",
            (int a, int b, int c, int d, int e, int f, int g, int h) =>
                TextResponses.Echo($"PUT {a}{b}{c}{d}{e}{f}{g}{h}"));
    }

    private static void MapPatch(WebApplication app)
    {
        app.MapPatch("/0", () => TextResponses.Echo("PATCH "));
        app.MapPatch("/1", (int a) => TextResponses.Echo($"PATCH {a}"));
        app.MapPatch("/2", (int a, int b) => TextResponses.Echo($"PATCH {a}{b}"));
        app.MapPatch("/3", (int a, int b, int c) => TextResponses.Echo($"PATCH {a}{b}{c}"));
        app.MapPatch("/4", (int a, int b, int c, int d) => TextResponses.Echo($"PATCH {a}{b}{c}{d}"));
        app.MapPatch("/5", (int a, int b, int c, int d, int e) => TextResponses.Echo($"PATCH {a}{b}{c}{d}{e}"));
        app.MapPatch(
            "/6",
            (int a, int b, int c, int d, int e, int f) => TextResponses.Echo($"PATCH {a}{b}{c}{d}{e}{f}"));
        app.MapPatch(
            "/7",
            (int a, int b, int c, int d, int e, int f, int g) => TextResponses.Echo($"PATCH {a}{b}{c}{d}{e}{f}{g}"));
        app.MapPatch(
            "/8",
            (int a, int b, int c, int d, int e, int f, int g, int h) =>
                TextResponses.Echo($"PATCH {a}{b}{c}{d}{e}{f}{g}{h}"));
    }

    private static void MapDelete(WebApplication app)
    {
        app.MapDelete("/0", () => TextResponses.Echo("DELETE "));
        app.MapDelete("/1", (int a) => TextResponses.Echo($"DELETE {a}"));
        app.MapDelete("/2", (int a, int b) => TextResponses.Echo($"DELETE {a}{b}"));
        app.MapDelete("/3", (int a, int b, int c) => TextResponses.Echo($"DELETE {a}{b}{c}"));
        app.MapDelete("/4", (int a, int b, int c, int d) => TextResponses.Echo($"DELETE {a}{b}{c}{d}"));
        app.MapDelete("/5", (int a, int b, int c, int d, int e) => TextResponses.Echo($"DELETE {a}{b}{c}{d}{e}"));
        app.MapDelete(
            "/6",
            (int a, int b, int c, int d, int e, int f) => TextResponses.Echo($"DELETE {a}{b}{c}{d}{e}{f}"));
        app.MapDelete(
            "/7",
            (int a, int b, int c, int d, int e, int f, int g) => TextResponses.Echo($"DELETE {a}{b}{c}{d}{e}{f}{g}"));
        app.MapDelete(
            "/8",
            (int a, int b, int c, int d, int e, int f, int g, int h) =>
                TextResponses.Echo($"DELETE {a}{b}{c}{d}{e}{f}{g}{h}"));
    }

    private static TheoryData<string, int> CreateOverloads()
    {
        var overloads = new TheoryData<string, int>();
        foreach (var method in new[] { "GET", "POST", "PUT", "PATCH", "DELETE" })
        {
            for (var count = 0; count <= 8; count++)
            {
                overloads.Add(method, count);
            }
        }

        return overloads;
    }
}
