using System.Runtime.CompilerServices;
using System.Text.Json;
using Foam.AspNetCore.AotTests.Endpoints;
using Foam.HostingFixtures.Domain;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc;

namespace Foam.AspNetCore.AotTests;

internal static class Program
{
    private const string Text = "200 text/plain; charset=utf-8 ";
    private const string Json = "200 application/json; charset=utf-8 ";
    private const string OpenApiDocument = "v1";

    public static async Task<int> Main()
    {
        Console.WriteLine($"dynamic code: {RuntimeFeature.IsDynamicCodeSupported}");
        if (!await RejectUnmappedGenericAtStartAsync())
        {
            return 1;
        }

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.TypeInfoResolverChain.Insert(0, EndpointJsonContext.Default)
        );
        builder.Services.AddKeyedSingleton("stock", new Stock(7));
        builder.Services.AddSingleton<IPriceList, PriceList>();
        builder.Services.AddSingleton<Repository>();
        builder.Services.AddOpenApi(
            OpenApiDocument,
            options => options.ShouldInclude = description => description.GroupName == OpenApiDocument);

        await using var app = builder.Build();
        app.MapOpenApi();
        app.MapGet("/products/{id:int}", (int id) => Products.GetProductById(id));
        app.MapGet("/search", (string term, int? page) => Responses.WriteText($"{term}:{page ?? 0}"));
        app.MapGet(
            "/types/{id:guid}",
            (Guid id, DateOnly date, DayOfWeek day) => Responses.WriteText($"{id}|{date:O}|{day}"));
        app.MapGet("/custom", (Sku sku, Slug slug) => Responses.WriteText($"{sku.Value}|{slug.Value}"));
        app.MapGet("/numbers", (int[] ids) => Responses.WriteText(string.Join(',', ids)));
        app.MapGet("/names", ([FromQuery] string[] names) => Responses.WriteText(string.Join(',', names)));
        app.MapGet("/header", ([FromHeader(Name = "X-Label")] string label) => Responses.WriteText(label));
        app.MapGet("/stock", ([FromKeyedServices("stock")] Stock stock) => Responses.WriteText($"stock {stock.Count}"));
        app.MapGet("/context", (HttpContext context) => Responses.WriteText(context.Request.Method));
        app.MapGet("/page", (int page = 3) => Responses.WriteText($"page {page}"));
        app.MapGet("/label", (string label = "draft") => Responses.WriteText(label));
        app.MapPost("/products", (ProductBody input) => Products.GetProductById(input.Id));
        app.MapGet(
            "/parameters",
            ([AsParameters] SearchRequest input) =>
                Responses.WriteText(
                    $"{input.Code.Value}|{string.Join(',', input.Tags.Select(tag => tag.Value))}|{input.Sort?.Value ?? "none"}"));
        app.MapGet("/bind", (Tenant tenant) => Responses.WriteText(tenant.Name));
        app.MapGet("/interface-bind", (InterfaceTenant tenant) => Responses.WriteText(tenant.Name));
        app.MapGet("/service", (Repository repository) => Responses.WriteText(repository.Name));
        app.MapPut("/counts", (CountBody input) => Responses.WriteText($"count {input.Count}"));
        app.MapPost("/form", ([FromForm] string name) => Responses.WriteText(name)).DisableAntiforgery();
        app.MapDelete("/products", () => Products.ClearProducts()).WithGroupName(OpenApiDocument);
        app.MapGet("/text", () => Responses.WriteText("plain text"));
        var filterValue = "filter did not run";
        app.MapGet("/filter/{id:int}", (int id) => Products.GetProductById(id))
            .AddEndpointFilter(
                async (context, next) =>
                {
                    var value = await next(context);
                    filterValue = value is Product product
                        ? $"filter saw Product({product.Id})"
                        : "filter did not see Product";
                    return value;
                });
        app.MapGet("/generic/{id:int}", (int id) => Responses.EchoValue(id));
        app.MapGet("/referenced", () => new GetPrice());
        LibraryEndpoints.Map(app);
        app.MapError((ProductNotFound error) => TypedResults.NotFound(error));
        app.MapGet("/errors/product/{id:int}", (int id) => Products.FindProduct(id));
        app.MapGet("/errors/generic", () => Responses.RejectValue("label"))
            .MapError((ProductNotFound error) => TypedResults.BadRequest(error));
        app.MapGet("/errors/referenced", () => new FindSupplierNumber(2))
            .MapError((SupplierNotFound error) => TypedResults.NotFound(error));
        app.MapGroup("/errors/composition")
            .MapError((ProductChanged error) => TypedResults.Conflict(error))
            .MapGet("/{id:int}", (int id) => Products.FindUnchangedProduct(id))
            .WithGroupName(OpenApiDocument);

        app.MapGet("/results/ok/{id:int}", (int id) => Products.ReturnProductOk(id)).WithGroupName(OpenApiDocument);
        app.MapGet("/results/union/{id:int}", (int id) => Products.ReturnProductOrNotFound(id))
            .WithGroupName(OpenApiDocument);

        await app.StartAsync();
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
        using var client = new HttpClient { BaseAddress = new Uri(addresses.Addresses.Single()) };
        var matches = true;

        await Check(HttpMethod.Get, "/products/1", Json + """{"id":1,"name":"P1"}""");
        await Check(HttpMethod.Get, "/products/abc", "404");
        await Check(HttpMethod.Get, "/search?term=a&page=2", Text + "a:2");
        await Check(HttpMethod.Get, "/search?term=a", Text + "a:0");
        await Check(HttpMethod.Get, "/search?term=a&page=bad", "400");
        await Check(HttpMethod.Get, "/search?page=3", "400");
        const string id = "0f8fad5b-d9cb-469f-a165-70867728950e";
        await Check(HttpMethod.Get, $"/types/{id}?date=2026-12-25&day=Friday", Text + $"{id}|2026-12-25|Friday");
        await Check(HttpMethod.Get, "/custom?sku=S1&slug=book", Text + "S1|slug-book");
        await Check(HttpMethod.Get, "/numbers?ids=1&ids=2", Text + "1,2");
        await Check(HttpMethod.Get, "/names?names=a&names=b", Text + "a,b");
        await Check(HttpMethod.Get, "/header", Text + "label");
        await Check(HttpMethod.Get, "/stock", Text + "stock 7");
        await Check(HttpMethod.Get, "/context", Text + "GET");
        await Check(HttpMethod.Get, "/page", Text + "page 3");
        await Check(HttpMethod.Get, "/page?page=5", Text + "page 5");
        await Check(HttpMethod.Get, "/label", Text + "draft");
        await Check(HttpMethod.Get, "/label?label=published", Text + "published");
        await Check(HttpMethod.Post, "/products", Json + """{"id":4,"name":"P4"}""", JsonBody("""{"id":4}"""));
        await Check(HttpMethod.Post, "/products", "400", JsonBody("""{"id":"""));
        await Check(HttpMethod.Post, "/products", "400", JsonBody("""{"id":"bad"}"""));
        await Check(HttpMethod.Post, "/products", "400", JsonBody("null"));
        await Check(HttpMethod.Post, "/products", "400", JsonBody(""));
        await Check(HttpMethod.Post, "/products", "415", new StringContent("id=4"));
        await Check(HttpMethod.Get, "/parameters?code=x", Text + "nested-x||none");
        await Check(
            HttpMethod.Get,
            "/parameters?code=x&tags=a&tags=b&sort=z",
            Text + "nested-x|nested-a,nested-b|nested-z");
        await Check(HttpMethod.Get, "/bind?tenant=blue", Text + "blue");
        await Check(HttpMethod.Get, "/interface-bind?tenant=blue", Text + "interface-blue");
        await Check(HttpMethod.Get, "/service", Text + "repository");
        await Check(HttpMethod.Put, "/counts", Text + "count 2", JsonBody("""{"count":2}"""));
        await Check(HttpMethod.Post, "/form", Text + "Ada", new FormUrlEncodedContent([new("name", "Ada")]));
        await Check(HttpMethod.Delete, "/products", "204");
        await Check(HttpMethod.Get, "/text", Text + "plain text");
        await Check(HttpMethod.Get, "/filter/9", Json + """{"id":9,"name":"P9"}""");
        await Check(HttpMethod.Get, "/generic/5", Json + "5");
        await Check(HttpMethod.Get, "/referenced", Json + "1");
        await Check(HttpMethod.Get, "/library/constructor?key=one", Text + "one");
        await Check(HttpMethod.Get, "/library/helper?key=two", Text + "two");
        await Check(HttpMethod.Get, "/library/conditional?key=three", Text + "three");
        await Check(HttpMethod.Get, "/library/cast?key=four", Text + "four");
        await Check(HttpMethod.Get, "/library/null-forgiving?key=five", Text + "five");
        await Check(HttpMethod.Get, "/library/anonymous?key=six", Text + "six");
        await Check(HttpMethod.Get, "/library/tagged?key=seven", Text + "seven");
        await Check(HttpMethod.Get, "/errors/product/2", "404 application/json; charset=utf-8 " + """{"id":2}""");
        await Check(HttpMethod.Get, "/errors/generic", "400 application/json; charset=utf-8 " + """{"id":3}""");
        await Check(
            HttpMethod.Get,
            "/errors/referenced",
            "404 application/json; charset=utf-8 " + """{"message":"Supplier 2 is not known."}""");
        await Check(HttpMethod.Get, "/errors/composition/1", "409 application/json; charset=utf-8 " + """{"id":1}""");
        await Check(HttpMethod.Get, "/errors/composition/2", "404 application/json; charset=utf-8 " + """{"id":2}""");
        await Check(HttpMethod.Get, "/results/ok/1", Json + """{"id":1,"name":"P1"}""");
        await Check(HttpMethod.Get, "/results/union/1", Json + """{"id":1,"name":"P1"}""");
        await Check(HttpMethod.Get, "/results/union/2", "404");
        matches &= await CheckOpenApiAsync(client);
        await app.StopAsync();
        Console.WriteLine(filterValue);
        return matches && filterValue == "filter saw Product(9)" ? 0 : 1;

        async Task Check(HttpMethod method, string path, string expected, HttpContent? content = null)
        {
            using var request = new HttpRequestMessage(method, path) { Content = content };
            request.Headers.Add("X-Label", "label");
            using var response = await client.SendAsync(request);
            var actual =
                $"{(int)response.StatusCode} {response.Content.Headers.ContentType} {await response.Content.ReadAsStringAsync()}".TrimEnd();
            Console.WriteLine($"{method} {path} -> {actual}");
            if (actual != expected)
            {
                Console.Error.WriteLine($"Expected {method} {path} -> {expected}");
                matches = false;
            }
        }
    }

    private static async Task<bool> CheckOpenApiAsync(HttpClient client)
    {
        await using var stream = await client.GetStreamAsync($"/openapi/{OpenApiDocument}.json");
        using var document = await JsonDocument.ParseAsync(stream);
        var paths = document.RootElement.GetProperty("paths");
        var clear = ResponseCodes(Responses("/products", "delete"));
        var find = ResponseCodes(Responses("/errors/composition/{id}", "get"));
        var ok = Responses("/results/ok/{id}", "get");
        var union = Responses("/results/union/{id}", "get");
        var okCodes = ResponseCodes(ok);
        var unionCodes = ResponseCodes(union);
        Console.WriteLine(
            $"OpenAPI: DELETE /products -> {clear}; GET /errors/composition/{{id}} -> {find}; "
                + $"GET /results/ok/{{id}} -> {okCodes}; GET /results/union/{{id}} -> {unionCodes}");
        return clear == "204"
            && find == "200,404,409"
            && okCodes == "200"
            && unionCodes == "200,404"
            && HasProductSchema(ok)
            && HasProductSchema(union);

        JsonElement Responses(string path, string verb)
            => paths.GetProperty(path).GetProperty(verb).GetProperty("responses");

        static string ResponseCodes(JsonElement responses)
            => string.Join(
                ',',
                responses.EnumerateObject().Select(static property => property.Name).Order(StringComparer.Ordinal));

        static bool HasProductSchema(JsonElement responses)
            => responses
                .GetProperty("200")
                .GetProperty("content")
                .GetProperty("application/json")
                .GetProperty("schema")
                .GetProperty("$ref")
                .GetString() == "#/components/schemas/Product";
    }

    private static async Task<bool> RejectUnmappedGenericAtStartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        app.MapGet("/unmapped-generic", () => Responses.RejectValue("label"));
        try
        {
            await app.StartAsync();
        }
        catch (InvalidOperationException exception)
            when (exception.Data["foam.code"] is "FOAM931"
                && exception.Message.Contains(
                    "'GET /unmapped-generic' has no MapError for 'Foam.AspNetCore.AotTests.ProductNotFound'",
                    StringComparison.Ordinal)
                && !app.Lifetime.ApplicationStarted.IsCancellationRequested
            )
        {
            Console.WriteLine("unmapped generic -> FOAM931 before listening");
            return true;
        }

        await app.StopAsync();
        Console.Error.WriteLine("Expected FOAM931 before the generic endpoint started.");
        return false;
    }

    private static StringContent JsonBody(string text) => new(text, null, "application/json");

    private sealed class PriceList : IPriceList;
}
