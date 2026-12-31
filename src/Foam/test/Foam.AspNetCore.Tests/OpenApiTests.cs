using System.Net;
using System.Text.Json;
using CookieCrumble;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
namespace Foam.AspNetCore.Tests;

public sealed class OpenApiTests
{
    [Fact]
    public async Task Document_Should_DescribeTheValue_When_TheStepReturnsARecord()
    {
        // arrange
        await using var app = await StartAsync(app =>
        {
            app.MapGet("/products/{id}", (int id) => new GetProductById(id));
            app.MapError((ProductNotFound error) => TypedResults.NotFound(error));
        });

        // act
        using var document = await ReadDocumentAsync(app);

        // assert
        Responses(document, "/products/{id}")
            .MatchInlineSnapshot(
                """
                {
                  "200": {
                    "description": "OK",
                    "content": {
                      "application/json": {
                        "schema": {
                          "$ref": "#/components/schemas/Product"
                        }
                      }
                    }
                  },
                  "404": {
                    "description": "Not Found",
                    "content": {
                      "application/json": {
                        "schema": {
                          "$ref": "#/components/schemas/ProductNotFound"
                        }
                      }
                    }
                  }
                }
                """);
    }

    [Fact]
    public async Task Document_Should_DescribeText_When_TheStepReturnsAString()
    {
        // arrange
        await using var app = await StartAsync(app => app.MapGet("/echo", () => TextResponses.Echo("label")));

        // act
        using var document = await ReadDocumentAsync(app);

        // assert
        Responses(document, "/echo")
            .MatchInlineSnapshot(
                """
                {
                  "200": {
                    "description": "OK",
                    "content": {
                      "text/plain": {
                        "schema": {
                          "type": "string"
                        }
                      }
                    }
                  }
                }
                """);
    }

    [Fact]
    public async Task Document_Should_DescribeNoContent_When_TheStepReturnsUnit()
    {
        // arrange
        await using var app = await StartAsync(app =>
            app.MapDelete("/products/{id}", (int id) => new DeleteProduct(id))
        );

        // act
        using var document = await ReadDocumentAsync(app);

        // assert
        Responses(document, "/products/{id}", "delete")
            .MatchInlineSnapshot(
                """
                {
                  "204": {
                    "description": "No Content"
                  }
                }
                """);
    }

    [Fact]
    public async Task Document_Should_DescribeTheMappedStatus_When_TheStepHasOneError()
    {
        // arrange
        await using var app = await StartAsync(app =>
            app.MapGet("/products/{id}", (int id) => new GetProductById(id))
                .MapError((ProductNotFound error) => TypedResults.NotFound(error))
        );

        // act
        using var document = await ReadDocumentAsync(app);

        // assert
        Responses(document, "/products/{id}")
            .MatchInlineSnapshot(
                """
                {
                  "200": {
                    "description": "OK",
                    "content": {
                      "application/json": {
                        "schema": {
                          "$ref": "#/components/schemas/Product"
                        }
                      }
                    }
                  },
                  "404": {
                    "description": "Not Found",
                    "content": {
                      "application/json": {
                        "schema": {
                          "$ref": "#/components/schemas/ProductNotFound"
                        }
                      }
                    }
                  }
                }
                """);
    }

    [Fact]
    public async Task Document_Should_DescribeBothStatuses_When_TwoErrorsMapToDifferentStatuses()
    {
        // arrange
        await using var app = await StartAsync(app =>
            app.MapDelete("/products/{id}", (int id) => new DeleteUnchangedProduct(id))
                .MapError((ProductNotFound error) => TypedResults.NotFound(error))
                .MapError((ProductChanged error) => TypedResults.Conflict(error))
        );

        // act
        using var document = await ReadDocumentAsync(app);

        // assert
        Responses(document, "/products/{id}", "delete")
            .MatchInlineSnapshot(
                """
                {
                  "204": {
                    "description": "No Content"
                  },
                  "404": {
                    "description": "Not Found",
                    "content": {
                      "application/json": {
                        "schema": {
                          "$ref": "#/components/schemas/ProductNotFound"
                        }
                      }
                    }
                  },
                  "409": {
                    "description": "Conflict",
                    "content": {
                      "application/json": {
                        "schema": {
                          "$ref": "#/components/schemas/ProductChanged"
                        }
                      }
                    }
                  }
                }
                """);
    }

    [Fact]
    public async Task Document_Should_DescribeBothBodies_When_TwoErrorsMapToOneStatus()
    {
        // arrange
        await using var app = await StartAsync(app =>
            app.MapDelete("/products/{id}", (int id) => new DeleteUnchangedProduct(id))
                .MapError((ProductNotFound error) => TypedResults.BadRequest(error))
                .MapError((ProductChanged error) => TypedResults.BadRequest(error))
        );

        // act
        using var document = await ReadDocumentAsync(app);

        // assert
        Responses(document, "/products/{id}", "delete")
            .MatchInlineSnapshot(
                """
                {
                  "204": {
                    "description": "No Content"
                  },
                  "400": {
                    "description": "Bad Request",
                    "content": {
                      "application/json": {
                        "schema": {
                          "anyOf": [
                            {
                              "$ref": "#/components/schemas/ProductChanged"
                            },
                            {
                              "$ref": "#/components/schemas/ProductNotFound"
                            }
                          ]
                        }
                      }
                    }
                  }
                }
                """);
    }

    [Fact]
    public async Task Document_Should_DescribeOneResponse_When_TwoErrorsMapToOneStatusAndBody()
    {
        // arrange
        await using var app = await StartAsync(app =>
            app.MapDelete("/products/{id}", (int id) => new DeleteUnchangedProduct(id))
                .MapError((ProductNotFound error) => TypedResults.BadRequest(error.Id))
                .MapError((ProductChanged error) => TypedResults.BadRequest(error.Id))
        );

        // act
        using var document = await ReadDocumentAsync(app);

        // assert
        Responses(document, "/products/{id}", "delete")
            .MatchInlineSnapshot(
                """
                {
                  "204": {
                    "description": "No Content"
                  },
                  "400": {
                    "description": "Bad Request",
                    "content": {
                      "application/json": {
                        "schema": {
                          "pattern": "^-?(?:0|[1-9]\\d*)$",
                          "type": [
                            "integer",
                            "string"
                          ],
                          "format": "int32"
                        }
                      }
                    }
                  }
                }
                """);
    }

    [Fact]
    public async Task Document_Should_AddResponseMetadataOnce_When_OneMappingCoversTwoErrors()
    {
        // arrange
        await using var app = await StartAsync(app =>
            app.MapDelete("/products/{id}", (int id) => new DeleteUnchangedProduct(id))
                .MapError((ProductError _) => TypedResults.BadRequest())
        );

        // act
        using var document = await ReadDocumentAsync(app);

        // assert
        var endpoint = app
            .Services.GetRequiredService<EndpointDataSource>()
            .Endpoints.OfType<RouteEndpoint>()
            .Single(endpoint => endpoint.RoutePattern.RawText == "/products/{id}");
        Assert.Single(
            endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>(),
            response => response.StatusCode == StatusCodes.Status400BadRequest);
        Assert.True(Responses(document, "/products/{id}", "delete").TryGetProperty("400", out _));
    }

    [Fact]
    public async Task Document_Should_ShowTheMappingOfEachEndpoint_When_ARouteMapsAnErrorDifferentlyThanTheApp()
    {
        // arrange
        await using var app = await StartAsync(app =>
        {
            app.MapError((ProductNotFound _) => TypedResults.NotFound());
            app.MapGet("/products/{id}", (int id) => new GetProductById(id));
            app.MapGet("/other/{id}", (int id) => new GetProductById(id))
                .MapError((ProductNotFound _) => TypedResults.Conflict());
        });

        // act
        using var document = await ReadDocumentAsync(app);

        // assert
        Responses(document, "/products/{id}")
            .MatchInlineSnapshot(
                """
                {
                  "200": {
                    "description": "OK",
                    "content": {
                      "application/json": {
                        "schema": {
                          "$ref": "#/components/schemas/Product"
                        }
                      }
                    }
                  },
                  "404": {
                    "description": "Not Found"
                  }
                }
                """);
        Responses(document, "/other/{id}")
            .MatchInlineSnapshot(
                """
                {
                  "200": {
                    "description": "OK",
                    "content": {
                      "application/json": {
                        "schema": {
                          "$ref": "#/components/schemas/Product"
                        }
                      }
                    }
                  },
                  "409": {
                    "description": "Conflict"
                  }
                }
                """);
    }

    [Fact]
    public async Task Document_Should_DescribeTheDerivedMapping_When_ItCanWinForADeclaredError()
    {
        // arrange
        await using var app = await StartAsync(app =>
        {
            app.MapError((ProductError _) => TypedResults.Conflict());
            app.MapGet("/product", () => new RejectProduct()).MapError((ProductNotFound _) => TypedResults.NotFound());
        });

        // act
        using var document = await ReadDocumentAsync(app);
        using var client = app.GetTestClient();
        using var response = await client.GetAsync("/product", TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Responses(document, "/product")
            .MatchInlineSnapshot(
                """
                {
                  "200": {
                    "description": "OK",
                    "content": {
                      "application/json": {
                        "schema": {
                          "pattern": "^-?(?:0|[1-9]\\d*)$",
                          "type": [
                            "integer",
                            "string"
                          ],
                          "format": "int32"
                        }
                      }
                    }
                  },
                  "404": {
                    "description": "Not Found"
                  },
                  "409": {
                    "description": "Conflict"
                  }
                }
                """);
    }

    [Fact]
    public async Task Document_Should_OmitTheDerivedMapping_When_ANearerMappingAlwaysWins()
    {
        // arrange
        await using var app = await StartAsync(app =>
        {
            app.MapError((ProductNotFound _) => TypedResults.NotFound());
            app.MapGroup("")
                .MapError((ProductError _) => TypedResults.Conflict())
                .MapGet("/nearer", () => new RejectProduct());
        });

        // act
        using var document = await ReadDocumentAsync(app);
        using var client = app.GetTestClient();
        using var response = await client.GetAsync("/nearer", TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Responses(document, "/nearer")
            .MatchInlineSnapshot(
                """
                {
                  "200": {
                    "description": "OK",
                    "content": {
                      "application/json": {
                        "schema": {
                          "pattern": "^-?(?:0|[1-9]\\d*)$",
                          "type": [
                            "integer",
                            "string"
                          ],
                          "format": "int32"
                        }
                      }
                    }
                  },
                  "409": {
                    "description": "Conflict"
                  }
                }
                """);
    }

    [Fact]
    public async Task Document_Should_OmitTheDerivedMapping_When_ALaterMappingAlwaysWins()
    {
        // arrange
        await using var app = await StartAsync(app =>
        {
            app.MapError((ProductError _) => TypedResults.Conflict());
            app.MapGet("/later", () => new RejectProduct())
                .MapError((ProductNotFound _) => TypedResults.BadRequest())
                .MapError((ProductNotFound _) => TypedResults.UnprocessableEntity());
        });

        // act
        using var document = await ReadDocumentAsync(app);
        using var client = app.GetTestClient();
        using var response = await client.GetAsync("/later", TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Responses(document, "/later")
            .MatchInlineSnapshot(
                """
                {
                  "200": {
                    "description": "OK",
                    "content": {
                      "application/json": {
                        "schema": {
                          "pattern": "^-?(?:0|[1-9]\\d*)$",
                          "type": [
                            "integer",
                            "string"
                          ],
                          "format": "int32"
                        }
                      }
                    }
                  },
                  "409": {
                    "description": "Conflict"
                  },
                  "422": {
                    "description": "Unprocessable Entity"
                  }
                }
                """);
    }

    [Fact]
    public async Task Document_Should_OmitTheStatus_When_TheMappingDoesNotDescribeIt()
    {
        // arrange
        await using var app = await StartAsync(app =>
            app.MapDelete("/products/{id}", (int id) => new DeleteUnchangedProduct(id))
                .MapError((ProductNotFound error) => TypedResults.Json(error, statusCode: 403))
                .MapError((ProductChanged _) => TypedResults.Problem(statusCode: 409))
        );

        // act
        using var document = await ReadDocumentAsync(app);

        // assert
        Responses(document, "/products/{id}", "delete")
            .MatchInlineSnapshot(
                """
                {
                  "204": {
                    "description": "No Content"
                  }
                }
                """);
    }

    [Fact]
    public async Task Document_Should_ShowTheStatus_When_TheRouteDeclaresItWithProduces()
    {
        // arrange
        await using var app = await StartAsync(app =>
            app.MapDelete("/products/{id}", (int id) => new DeleteUnchangedProduct(id))
                .MapError((ProductNotFound error) => TypedResults.Json(error, statusCode: 403))
                .MapError((ProductChanged _) => TypedResults.Problem(statusCode: 409))
                .Produces<Product>(200)
                .Produces<ProductNotFound>(403)
                .ProducesProblem(409)
        );

        // act
        using var document = await ReadDocumentAsync(app);

        // assert
        var responses = Responses(document, "/products/{id}", "delete");
        Assert.True(responses.TryGetProperty("200", out _));
        Assert.True(responses.TryGetProperty("403", out _));
        Assert.True(responses.TryGetProperty("409", out _));
        responses.MatchInlineSnapshot(
            """
            {
              "200": {
                "description": "OK",
                "content": {
                  "application/json": {
                    "schema": {
                      "$ref": "#/components/schemas/Product"
                    }
                  }
                }
              },
              "204": {
                "description": "No Content"
              },
              "403": {
                "description": "Forbidden",
                "content": {
                  "application/json": {
                    "schema": {
                      "$ref": "#/components/schemas/ProductNotFound"
                    }
                  }
                }
              },
              "409": {
                "description": "Conflict",
                "content": {
                  "application/problem+json": {
                    "schema": {
                      "$ref": "#/components/schemas/ProblemDetails"
                    }
                  }
                }
              }
            }
            """);
    }

    [Theory]
    [InlineData("ok")]
    [InlineData("created")]
    [InlineData("union")]
    [InlineData("result")]
    [InlineData("mapped")]
    public async Task Document_Should_MatchAnOrdinaryHandler_When_TheStepReturnsAnIResult(string endpoint)
    {
        // arrange
        var product = new Product(1, "Desk");
        await using var app = await StartAsync(app =>
        {
            var ordinary = app.MapGroup("/ordinary");
            ordinary.MapGet("/ok", () => TypedResults.Ok(product));
            ordinary.MapGet("/created", () => TypedResults.Created("/products/1", product));
            ordinary.MapGet(
                "/union",
                Results<Ok<Product>, NotFound> (int id) =>
                    id == product.Id ? TypedResults.Ok(product) : TypedResults.NotFound());
            ordinary.MapGet("/result", IResult () => TypedResults.Accepted("/products/1"));
            ordinary.MapGet(
                "/mapped",
                Results<Ok<Product>, NotFound<ProductNotFound>> (int id) =>
                    id == product.Id ? TypedResults.Ok(product) : TypedResults.NotFound(new ProductNotFound(id)));

            var steps = app.MapGroup("/step");
            steps.MapGet("/ok", () => new ReturnProductOk(product));
            steps.MapGet("/created", () => new ReturnProductCreated(product));
            steps.MapGet("/union", (int id) => new ReturnProductOrNotFound(product with { Id = id }));
            steps.MapGet("/result", () => new AcceptProduct(product.Id));
            steps
                .MapGet("/mapped", (int id) => new FindProductOk(product with { Id = id }))
                .MapError((ProductNotFound error) => TypedResults.NotFound(error));
        });

        // act
        using var document = await ReadDocumentAsync(app);

        // assert
        var ordinaryResponses = Responses(document, $"/ordinary/{endpoint}");
        var stepResponses = Responses(document, $"/step/{endpoint}");
        Assert.True(
            JsonElement.DeepEquals(ordinaryResponses, stepResponses),
            $"Ordinary: {ordinaryResponses}\nStep: {stepResponses}");
        var json = document.RootElement.GetRawText();
        Assert.DoesNotContain("IStep", json, StringComparison.Ordinal);
        Assert.DoesNotContain("IPlan", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Document_Should_KeepTheDeclaredResponse_When_TheStepReturnsAnIResult()
    {
        // arrange
        await using var app = await StartAsync(app =>
            app.MapPost("/products/{id}", (int id) => new AcceptProduct(id)).Produces(StatusCodes.Status202Accepted)
        );

        // act
        using var document = await ReadDocumentAsync(app);

        // assert
        Responses(document, "/products/{id}", "post")
            .MatchInlineSnapshot(
                """
                {
                  "202": {
                    "description": "Accepted"
                  }
                }
                """);
    }

    [Fact]
    public async Task Document_Should_DescribeTheParameters_When_TheHandlerBindsRouteQueryAndBody()
    {
        // arrange
        await using var app = await StartAsync(app =>
        {
            app.MapPost("/ordinary/{id}", (int id, string name, [FromBody] Product product) => product);
            app.MapPost("/step/{id}", (int id, string name, [FromBody] Product product) => new SaveProduct(product));
        });

        // act
        using var document = await ReadDocumentAsync(app);

        // assert
        var ordinary = Operation(document, "/ordinary/{id}", "post");
        var step = Operation(document, "/step/{id}", "post");
        var parameters = step.GetProperty("parameters");
        Assert.True(JsonElement.DeepEquals(ordinary.GetProperty("parameters"), parameters));
        Assert.True(JsonElement.DeepEquals(ordinary.GetProperty("requestBody"), step.GetProperty("requestBody")));
        parameters.MatchInlineSnapshot(
            """
            [
              {
                "name": "id",
                "in": "path",
                "required": true,
                "schema": {
                  "pattern": "^-?(?:0|[1-9]\\d*)$",
                  "type": [
                    "integer",
                    "string"
                  ],
                  "format": "int32"
                }
              },
              {
                "name": "name",
                "in": "query",
                "required": true,
                "schema": {
                  "type": "string"
                }
              }
            ]
            """);
    }

    [Fact]
    public async Task Document_Should_NotMentionIStep_When_AnEndpointReturnsAStep()
    {
        // arrange
        await using var app = await StartAsync(app => app.MapDelete("/products", () => new DeleteProduct(1)));

        // act
        using var document = await ReadDocumentAsync(app);

        // assert
        Assert.DoesNotContain("IStep", document.RootElement.GetRawText(), StringComparison.Ordinal);
    }

    private static JsonElement Responses(JsonDocument document, string path, string verb = "get")
        => Operation(document, path, verb).GetProperty("responses");

    private static JsonElement Operation(JsonDocument document, string path, string verb)
        => document.RootElement.GetProperty("paths").GetProperty(path).GetProperty(verb);

    private static async Task<JsonDocument> ReadDocumentAsync(WebApplication app)
    {
        using var client = app.GetTestClient();
        await using var stream = await client.GetStreamAsync("/openapi/v1.json", TestContext.Current.CancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: TestContext.Current.CancellationToken);
    }

    private static Task<WebApplication> StartAsync(Action<WebApplication> configure)
        => TestApp.StartAsync(
            app =>
            {
                app.MapOpenApi();
                configure(app);
            },
            services => services.AddOpenApi());
}
