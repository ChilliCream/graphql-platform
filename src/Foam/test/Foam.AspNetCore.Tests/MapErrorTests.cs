using System.Net;
using Foam.HostingFixtures.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace Foam.AspNetCore.Tests;

public sealed class MapErrorTests
{
    [Fact]
    public async Task MapError_Should_AnswerWithTheMappedResult_When_TheMappingIsOnTheApp()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
        {
            app.MapError((ProductNotFound error) => TypedResults.NotFound(error));
            app.MapGet("/product", () => new GetProductById(2));
        });

        // act
        using var response = await GetAsync(app, "/product");

        // assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("""{"id":2}""", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task MapError_Should_AnswerWithTheMappedResult_When_TheMappingIsOnAGroup()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
            app.MapGroup("/products")
                .MapError((ProductNotFound _) => TypedResults.NotFound())
                .MapGet("/one", () => new GetProductById(2))
        );

        // act
        using var response = await GetAsync(app, "/products/one");

        // assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task MapError_Should_AnswerWithTheMappedResult_When_TheMappingIsOnTheRoute()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
            app.MapGet("/product", () => new GetProductById(2)).MapError((ProductNotFound _) => TypedResults.NotFound())
        );

        // act
        using var response = await GetAsync(app, "/product");

        // assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task MapError_Should_PreferTheRoute_When_AGroupMapsTheSameError()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
        {
            var group = app.MapGroup("/products").MapError((ProductNotFound _) => TypedResults.Conflict());
            group.MapGet("/one", () => new GetProductById(2)).MapError((ProductNotFound _) => TypedResults.NotFound());
        });

        // act
        using var response = await GetAsync(app, "/products/one");

        // assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task MapError_Should_PreferTheInnerGroup_When_AnOuterGroupMapsTheSameError()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
        {
            var outer = app.MapGroup("/outer").MapError((ProductNotFound _) => TypedResults.Conflict());
            outer
                .MapGroup("/inner")
                .MapError((ProductNotFound _) => TypedResults.NotFound())
                .MapGet("/product", () => new GetProductById(2));
        });

        // act
        using var response = await GetAsync(app, "/outer/inner/product");

        // assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task MapError_Should_PreferTheGroup_When_TheAppMapsTheSameError()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
        {
            app.MapError((ProductNotFound _) => TypedResults.Conflict());
            app.MapGroup("/products")
                .MapError((ProductNotFound _) => TypedResults.NotFound())
                .MapGet("/one", () => new GetProductById(2));
        });

        // act
        using var response = await GetAsync(app, "/products/one");

        // assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task MapError_Should_Apply_When_ItIsCalledAfterTheEndpointIsMapped()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
        {
            var group = app.MapGroup("/products");
            group.MapGet("/one", () => new GetProductById(2));
            group.MapError((ProductNotFound _) => TypedResults.Conflict());
            group.MapError((ProductNotFound _) => TypedResults.NotFound());
        });

        // act
        using var response = await GetAsync(app, "/products/one");

        // assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task MapError_Should_CoverADerivedError_When_TheMappingIsForItsBaseType()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
            app.MapGet("/product", () => new GetProductById(2)).MapError((ProductError _) => TypedResults.NotFound())
        );

        // act
        using var response = await GetAsync(app, "/product");

        // assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task MapError_Should_PreferTheDerivedType_When_BothAreMappedAtOneLevel()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
            app.MapGet("/product", () => new GetProductById(2))
                .MapError((ProductNotFound _) => TypedResults.NotFound())
                .MapError((ProductError _) => TypedResults.Conflict())
        );

        // act
        using var response = await GetAsync(app, "/product");

        // assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task MapError_Should_PreferTheNearerBaseType_When_TheDerivedTypeIsMappedFartherAway()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
        {
            app.MapError((ProductNotFound _) => TypedResults.Conflict());
            app.MapGet("/product", () => new GetProductById(2)).MapError((ProductError _) => TypedResults.NotFound());
        });

        // act
        using var response = await GetAsync(app, "/product");

        // assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(1, HttpStatusCode.Conflict)]
    [InlineData(2, HttpStatusCode.NotFound)]
    public async Task MapError_Should_MapEachError_When_ACompositionDeclaresTwo(int id, HttpStatusCode expected)
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
            app.MapGet("/product/{id:int}", (int id) => new FindUnchangedProduct(id))
                .MapError((ProductNotFound _) => TypedResults.NotFound())
                .MapError((ProductChanged _) => TypedResults.Conflict())
        );

        // act
        using var response = await GetAsync(app, $"/product/{id}");

        // assert
        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task MapError_Should_MapTheError_When_TheStepIsGeneric()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
            app.MapGet("/product", () => new RejectValue<string>("label"))
                .MapError((ProductNotFound _) => TypedResults.NotFound())
        );

        // act
        using var response = await GetAsync(app, "/product");

        // assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task MapError_Should_MapTheError_When_TheStepIsInAReferencedProject()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
            app.MapGet("/supplier", () => new FindSupplierNumber(2))
                .MapError((SupplierNotFound _) => TypedResults.NotFound())
        );

        // act
        using var response = await GetAsync(app, "/supplier");

        // assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task MapError_Should_RunThePlainResult_When_TheMappingReturnsIResult()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
            app.MapGet("/product", () => new GetProductById(2)).MapError((ProductNotFound _) => Results.NotFound())
        );

        // act
        using var response = await GetAsync(app, "/product");

        // assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task MapError_Should_Work_When_TheErrorTypeIsGivenAsATypeArgument()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
            app.MapGet("/product", () => new GetProductById(2)).MapError<ProductNotFound>(_ => TypedResults.NotFound())
        );

        // act
        using var response = await GetAsync(app, "/product");

        // assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task MapError_Should_KeepMappingsApart_When_TwoApplicationsRunInOneProcess()
    {
        // arrange
        await using var first = await TestApp.StartAsync(static app =>
        {
            app.MapError((ProductNotFound _) => TypedResults.Conflict());
            app.MapGet("/product", () => new GetProductById(2));
        });
        await using var second = await TestApp.StartAsync(static app =>
        {
            app.MapError((ProductNotFound _) => TypedResults.NotFound());
            app.MapGet("/product", () => new GetProductById(2));
        });

        // act
        using var firstResponse = await GetAsync(first, "/product");
        using var secondResponse = await GetAsync(second, "/product");

        // assert
        Assert.Equal(HttpStatusCode.Conflict, firstResponse.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, secondResponse.StatusCode);
    }

    [Fact]
    public async Task MapError_Should_ResolveBothExtensions_When_AProgramMapsStepAndHttpErrors()
    {
        // arrange
        await using var app = TestApp.Create();
        IStep<Product> step = new GetProductById(2);

        // act
        var mappedStep = step.MapError(static error => error);
        var mappedApp = app.MapError((ProductNotFound _) => TypedResults.NotFound());

        // assert
        Assert.NotSame(step, mappedStep);
        Assert.Same(app, mappedApp);
    }

    [Fact]
    public async Task MapGet_Should_ThrowFOAM931_When_AnEndpointAddedAfterTheStartFailsUnmapped()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app => app.MapGet("/ordinary", () => "ordinary"));
        app.MapGet("/late", () => new GetProductById(2));

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => GetAsync(app, "/late"));

        // assert
        Assert.Equal("FOAM931", exception.Data["foam.code"]);
        Assert.Contains("'GET /late' has no MapError", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MapError_Should_UseTheDerivedTypeMapping_When_TheStepDeclaresABaseType(bool mapOnRoute)
    {
        // arrange
        await using var app = await TestApp.StartAsync(app =>
        {
            app.MapError((ProductError _) => TypedResults.Conflict());
            var route = app.MapGet("/product", () => new RejectProduct());
            if (mapOnRoute)
            {
                route.MapError((ProductNotFound _) => TypedResults.NotFound());
            }
            else
            {
                app.MapError((ProductNotFound _) => TypedResults.NotFound());
            }
        });

        // act
        using var response = await GetAsync(app, "/product");

        // assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task MapError_Should_UseTheInterfaceMapping_When_TheErrorImplementsIt()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
            app.MapGet("/product", () => new GetProductById(2)).MapError((IErrorWithId _) => TypedResults.NotFound())
        );

        // act
        using var response = await GetAsync(app, "/product");

        // assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.NotFound)]
    [InlineData(true, HttpStatusCode.Conflict)]
    public async Task MapError_Should_UseTheLastMapping_When_TwoUnrelatedInterfacesMatch(
        bool reverse,
        HttpStatusCode expected)
    {
        // arrange
        await using var app = await TestApp.StartAsync(app =>
        {
            var route = app.MapGet("/product", () => new GetProductById(2));
            if (reverse)
            {
                route.MapError((IErrorWithId _) => TypedResults.NotFound());
                route.MapError((IProductError _) => TypedResults.Conflict());
            }
            else
            {
                route.MapError((IProductError _) => TypedResults.Conflict());
                route.MapError((IErrorWithId _) => TypedResults.NotFound());
            }
        });

        // act
        using var response = await GetAsync(app, "/product");

        // assert
        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task MapError_Should_UseTheDeclaredInterface_When_TheValueImplementsItDynamically()
    {
        // arrange
        await using var app = await TestApp.StartAsync(static app =>
        {
            app.MapError((IProductError _) => TypedResults.Conflict());
            app.MapGet("/product", () => new RejectWithDynamicError());
        });

        // act
        using var response = await GetAsync(app, "/product");

        // assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    private static async Task<HttpResponseMessage> GetAsync(WebApplication app, string path)
    {
        using var client = app.GetTestClient();
        return await client.GetAsync(path, TestContext.Current.CancellationToken);
    }
}
