using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using static Foam.AspNetCore.Tests.Steps;

namespace Foam.AspNetCore.Tests;

public sealed class StepEndpointTests
{
    [Fact]
    public async Task MapGet_Should_WriteTheValueAsJson_When_TheHandlerReturnsAStep()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
            app.MapGet("/products/{id:int}", (int id) => GetProductById(id))
        );

        // act
        using var response = await GetAsync(app, "/products/1");

        // assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Equal("""{"id":1,"name":"Desk"}""", await ReadAsync(response));
    }

    [Fact]
    public async Task MapGet_Should_WriteText_When_TheValueIsAString()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app => app.MapGet("/", () => Echo("text")));

        // act
        using var response = await GetAsync(app, "/");

        // assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/plain; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Equal("text", await ReadAsync(response));
    }

    [Theory]
    [InlineData("/page", "page 3")]
    [InlineData("/page?page=5", "page 5")]
    [InlineData("/label", "draft")]
    [InlineData("/label?label=published", "published")]
    public async Task MapGet_Should_BindTheQueryValueOrDefault_When_TheHandlerParameterHasADefault(
        string path,
        string expected)
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
        {
            app.MapGet("/page", (int page = 3) => Echo($"page {page}"));
            app.MapGet("/label", (string label = "draft") => Echo(label));
        });

        // act
        using var response = await GetAsync(app, path);

        // assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, await ReadAsync(response));
    }

    [Fact]
    public async Task MapGet_Should_AnswerLikeAHandlerWithAFilter_When_TheValueIsNull()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
        {
            app.MapGet("/step", () => Echo(null));
            app.MapGet("/value", () => (string?)null).AddEndpointFilter(static (context, next) => next(context));
        });

        // act
        using var actual = await GetAsync(app, "/step");
        using var expected = await GetAsync(app, "/value");

        // assert
        Assert.Equal(HttpStatusCode.OK, actual.StatusCode);
        Assert.Equal("null", await ReadAsync(actual));
        Assert.Equal(expected.StatusCode, actual.StatusCode);
        Assert.Equal(expected.Content.Headers.ContentType, actual.Content.Headers.ContentType);
        Assert.Equal(await ReadAsync(expected), await ReadAsync(actual));
    }

    [Fact]
    public async Task MapPut_Should_RunTheResult_When_TheValueIsAnIResult()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
            app.MapPut("/products/{id:int}", (int id) => AcceptProduct(id))
        );

        // act
        using var response = await app.GetTestClient()
            .PutAsync("/products/1", content: null, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("/products/1", response.Headers.Location?.ToString());
        Assert.Empty(await ReadAsync(response));
    }

    [Fact]
    public async Task MapDelete_Should_AnswerNoContent_When_TheValueIsUnit()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
            app.MapDelete("/products/{id:int}", (int id) => DeleteProduct(id))
        );

        // act
        using var response = await app.GetTestClient()
            .DeleteAsync("/products/1", TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Null(response.Content.Headers.ContentType);
        Assert.Empty(await ReadAsync(response));
    }

    [Fact]
    public async Task MapGet_Should_UseTheServicesAndTheTokenOfTheRequest_When_TheStepRuns()
    {
        // arrange
        using var aborted = new CancellationTokenSource();
        RequestState? requestState = null;
        object? value = null;
        await using var app = await TestApp.StartAsync(
            app =>
            {
                app.Use(
                    (context, next) =>
                    {
                        context.RequestAborted = aborted.Token;
                        requestState = context.RequestServices.GetRequiredService<RequestState>();
                        return next(context);
                    });
                app.MapGet("/", () => CaptureRequest())
                    .AddEndpointFilter(
                        async (context, next) =>
                        {
                            value = await next(context);
                            return TypedResults.Ok();
                        });
            },
            static services => services.AddScoped<RequestState>());

        // act
        using var response = await GetAsync(app, "/");

        // assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(requestState);
        Assert.Same(requestState, value);
        Assert.Equal(aborted.Token, requestState.Token);
    }

    [Fact]
    public async Task MapGet_Should_ReportTheStepToAListener_When_AddFoamRegistersOne()
    {
        // arrange
        var listener = new CallListener();
        await using var app = await TestApp.StartAsync(
            static app => app.MapGet("/products/{id:int}", (int id) => GetProductById(id)),
            services => services.AddFoam().AddDiagnosticEventListener(listener));

        // act
        using var response = await GetAsync(app, "/products/1");

        // assert
        Assert.Equal("""{"id":1,"name":"Desk"}""", await ReadAsync(response));
        Assert.Equal(["GetProductById"], listener.Calls);
    }

    [Fact]
    public async Task MapPost_Should_AnswerBadRequestWithoutRunningTheStep_When_TheBodyIsMalformed()
    {
        // arrange
        var counter = new RunCounter();
        await using var app = await TestApp.StartAsync(
            static app => app.MapPost("/products", (Product product) => SaveProduct(product)),
            services => services.AddSingleton(counter));
        using var malformed = new StringContent("{", Encoding.UTF8, "application/json");
        using var valid = new StringContent("""{"id":1,"name":"Desk"}""", Encoding.UTF8, "application/json");

        // act
        using var rejected = await app.GetTestClient()
            .PostAsync("/products", malformed, TestContext.Current.CancellationToken);
        var runsAfterMalformed = counter.Runs;
        using var accepted = await app.GetTestClient()
            .PostAsync("/products", valid, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Empty(await ReadAsync(rejected));
        Assert.Equal(0, runsAfterMalformed);
        Assert.Equal("""{"id":1,"name":"Desk"}""", await ReadAsync(accepted));
        Assert.Equal(1, counter.Runs);
    }

    [Fact]
    public async Task MapGet_Should_GiveTheValueToTheFilters_When_TheApplicationAddsOne()
    {
        // arrange
        var values = new List<object?>();
        await using var app = await TestApp.StartAsync(app =>
        {
            var group = app.MapGroup("/products");
            group.AddEndpointFilter(RecordAsync);
            group.MapGet("/{id:int}", (int id) => GetProductById(id)).AddEndpointFilter(RecordAsync);
        });

        // act
        using var response = await GetAsync(app, "/products/1");

        // assert
        Assert.Equal("""{"id":1,"name":"Desk"}""", await ReadAsync(response));
        Assert.Equal([new Product(1, "Desk"), new Product(1, "Desk")], values);

        async ValueTask<object?> RecordAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
        {
            var value = await next(context);
            values.Add(value);
            return value;
        }
    }

    [Fact]
    public async Task MapGet_Should_NotRunTheStep_When_AFilterShortCircuits()
    {
        // arrange
        var listener = new CallListener();
        await using var app = await TestApp.StartAsync(
            static app =>
                app.MapGet("/", () => Echo("step"))
                    .AddEndpointFilter(static (context, next) => ValueTask.FromResult<object?>("short circuit")),
            services => services.AddFoam().AddDiagnosticEventListener(listener));

        // act
        using var response = await GetAsync(app, "/");

        // assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("short circuit", await ReadAsync(response));
        Assert.Empty(listener.Calls);
    }

    [Fact]
    public async Task MapGet_Should_WriteTheNewValue_When_AFilterReplacesTheStepValue()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
            app.MapGet("/", () => Echo("step"))
                .AddEndpointFilter(static async (context, next) => $"changed {await next(context)}")
        );

        // act
        using var response = await GetAsync(app, "/");

        // assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("changed step", await ReadAsync(response));
    }

    [Fact]
    public async Task MapGet_Should_ThrowWithTheErrorType_When_TheStepReturnsADeclaredError()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
            app.MapGet("/products/{id:int}", (int id) => GetProductById(id))
        );

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => GetAsync(app, "/products/2"));

        // assert
        Assert.Equal(
            "The step of this endpoint returned the declared error 'Foam.AspNetCore.Tests.ProductNotFound', "
                + "which has no response.",
            exception.Message);
    }

    [Fact]
    public async Task MapGet_Should_PassTheExceptionOn_When_TheStepThrows()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app => app.MapGet("/", () => ThrowNotSupported()));

        // act
        var exception = await Assert.ThrowsAsync<NotSupportedException>(() => GetAsync(app, "/"));

        // assert
        Assert.Equal("Not supported.", exception.Message);
    }

    [Fact]
    public async Task MapGet_Should_RunTheStep_When_TheEndpointIsInARouteGroup()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
            app.MapGroup("/group").MapGet("/products/{id:int}", (int id) => GetProductById(id))
        );

        // act
        using var response = await GetAsync(app, "/group/products/1");

        // assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("""{"id":1,"name":"Desk"}""", await ReadAsync(response));
    }

    private static Task<HttpResponseMessage> GetAsync(WebApplication app, string path)
        => app.GetTestClient().GetAsync(path, TestContext.Current.CancellationToken);

    private static Task<string> ReadAsync(HttpResponseMessage response)
        => response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    private sealed class CallListener : StepListener
    {
        public List<string> Calls { get; } = [];

        public override bool CanHandle(StepInfo step) => true;

        public override IDisposable Execute(StepInfo step)
        {
            Calls.Add(step.Name);
            return EmptyScope;
        }
    }
}
