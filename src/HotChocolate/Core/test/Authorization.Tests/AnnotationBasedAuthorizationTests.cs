using System.Security.Claims;
using System.Text;
using CookieCrumble;
using HotChocolate.Authorization;
using HotChocolate.Execution;
using HotChocolate.Resolvers;
using HotChocolate.Types;
using HotChocolate.Types.Descriptors;
using HotChocolate.Types.Relay;
using HotChocolate.Utilities;
using Microsoft.Extensions.DependencyInjection;
using static HotChocolate.WellKnownContextData;
using NamedTypeNode = HotChocolate.Language.NamedTypeNode;
using NonNullTypeNode = HotChocolate.Language.NonNullTypeNode;

namespace HotChocolate.AspNetCore.Authorization;

public class AnnotationBasedAuthorizationTests
{
    [Fact]
    public async Task Authorize_Person_NoAccess()
    {
        // arrange
        var handler = new AuthHandler(
            resolver: AuthorizeResult.NotAllowed,
            validation: AuthorizeResult.Allowed);
        var services = CreateServices(handler);
        var executor = await services.GetRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              person(id: "UGVyc29uCmRhYmM=") {
                name
              }
            }
            """);

        // assert
        Snapshot
            .Create()
            .Add(result)
            .MatchInline(
                """
                {
                  "errors": [
                    {
                      "message": "The current user is not authorized to access this resource.",
                      "locations": [
                        {
                          "line": 2,
                          "column": 3
                        }
                      ],
                      "path": [
                        "person"
                      ],
                      "extensions": {
                        "code": "AUTH_NOT_AUTHORIZED"
                      }
                    }
                  ],
                  "data": {
                    "person": null
                  }
                }
                """);
    }

    [Fact]
    public async Task Authorize_Person_NoAccess_EnsureNotCached()
    {
        // arrange
        var results = new Stack<AuthorizeResult>();
        results.Push(AuthorizeResult.NotAllowed);
        results.Push(AuthorizeResult.Allowed);

        var handler = new AuthHandler2(results);
        var services = CreateServices(handler);
        var executor = await services.GetRequestExecutorAsync();

        // act
        await executor.ExecuteAsync(
            """
            {
              person(id: "UGVyc29uCmRhYmM=") {
                name
              }
            }
            """);

        var result = await executor.ExecuteAsync(
            """
            {
              person(id: "UGVyc29uCmRhYmM=") {
                name
              }
            }
            """);

        // assert
        Snapshot
            .Create()
            .Add(result)
            .MatchInline(
                """
                {
                  "errors": [
                    {
                      "message": "The current user is not authorized to access this resource.",
                      "extensions": {
                        "code": "AUTH_NOT_AUTHORIZED"
                      }
                    }
                  ]
                }
                """);
    }

    [Fact]
    public async Task Authorize_Query_NoAccess()
    {
        // arrange
        var handler = new AuthHandler(
            resolver: AuthorizeResult.Allowed,
            validation: AuthorizeResult.NotAllowed);
        var services = CreateServices(handler);
        var executor = await services.GetRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              person(id: "UGVyc29uCmRhYmM=") {
                name
              }
            }
            """);

        // assert
        Snapshot
            .Create()
            .Add(result)
            .MatchInline(
                """
                {
                  "errors": [
                    {
                      "message": "The current user is not authorized to access this resource.",
                      "extensions": {
                        "code": "AUTH_NOT_AUTHORIZED"
                      }
                    }
                  ]
                }
                """);

        Assert.NotNull(result.ContextData);
        Assert.True(result.ContextData!.TryGetValue(HttpStatusCode, out var value));
        Assert.Equal(401, value);
    }

    [Fact]
    public async Task Authorize_Person_AllowAnonymous()
    {
        // arrange
        var handler = new AuthHandler(
            resolver: AuthorizeResult.NotAllowed,
            validation: AuthorizeResult.Allowed);
        var services = CreateServices(handler);
        var executor = await services.GetRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              person(id: "UGVyc29uCmRhYmM=") {
                name
              }
              person2(id: "UGVyc29uCmRhYmM=") {
                name
              }
            }
            """);

        // assert
        Snapshot
            .Create()
            .Add(result)
            .MatchInline(
                """
                {
                  "errors": [
                    {
                      "message": "The current user is not authorized to access this resource.",
                      "locations": [
                        {
                          "line": 2,
                          "column": 3
                        }
                      ],
                      "path": [
                        "person"
                      ],
                      "extensions": {
                        "code": "AUTH_NOT_AUTHORIZED"
                      }
                    }
                  ],
                  "data": {
                    "person": null,
                    "person2": {
                      "name": "Joe"
                    }
                  }
                }
                """);
    }

    [Fact]
    public async Task Authorize_CityOrStreet_Skip_Auth_When_Street()
    {
        // arrange
        var handler = new AuthHandler(
            resolver: (context, _) =>
                context.Result is Street or null
                    ? AuthorizeResult.Allowed
                    : AuthorizeResult.NotAllowed,
            validation: (_, _) => AuthorizeResult.Allowed);
        var services = CreateServices(handler);
        var executor = await services.GetRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              cityOrStreet(street: true) {
                __typename
              }
            }
            """);

        // assert
        Snapshot
            .Create()
            .Add(result)
            .MatchInline(
                """
                {
                  "data": {
                    "cityOrStreet": {
                      "__typename": "Street"
                    }
                  }
                }
                """);
    }

    [Fact]
    public async Task Authorize_CityOrStreet_Enforce_Auth_When_City()
    {
        // arrange
        var handler = new AuthHandler(
            resolver: (context, _) => context.Result is Street
                ? AuthorizeResult.Allowed
                : AuthorizeResult.NotAllowed,
            validation: (_, _) => AuthorizeResult.Allowed);
        var services = CreateServices(handler);
        var executor = await services.GetRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              cityOrStreet(street: false) {
                __typename
              }
            }
            """);

        // assert
        Snapshot
            .Create()
            .Add(result)
            .MatchInline(
                """
                {
                  "errors": [
                    {
                      "message": "The current user is not authorized to access this resource.",
                      "locations": [
                        {
                          "line": 2,
                          "column": 3
                        }
                      ],
                      "path": [
                        "cityOrStreet"
                      ],
                      "extensions": {
                        "code": "AUTH_NOT_AUTHORIZED"
                      }
                    }
                  ],
                  "data": {
                    "cityOrStreet": null
                  }
                }
                """);
    }

    [Fact]
    public async Task Authorize_Field_Auth_Not_Allowed()
    {
        // arrange
        var handler = new AuthHandler(
            resolver: (_, _) => AuthorizeResult.NotAllowed,
            validation: (_, _) => AuthorizeResult.Allowed);
        var services = CreateServices(handler);
        var executor = await services.GetRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              thisIsAuthorized
            }
            """);

        // assert
        Snapshot
            .Create()
            .Add(result)
            .MatchInline(
                """
                {
                  "errors": [
                    {
                      "message": "The current user is not authorized to access this resource.",
                      "locations": [
                        {
                          "line": 2,
                          "column": 3
                        }
                      ],
                      "path": [
                        "thisIsAuthorized"
                      ],
                      "extensions": {
                        "code": "AUTH_NOT_AUTHORIZED"
                      }
                    }
                  ],
                  "data": {
                    "thisIsAuthorized": null
                  }
                }
                """);
    }

    [Fact]
    public async Task Authorize_Field_Auth_Not_Allowed_On_Validation()
    {
        // arrange
        var handler = new AuthHandler(
            resolver: (_, _) => AuthorizeResult.Allowed,
            validation: (_, d) => d.Policy.EqualsOrdinal("READ_AUTH")
                ? AuthorizeResult.NotAllowed
                : AuthorizeResult.Allowed);
        var services = CreateServices(handler);
        var executor = await services.GetRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              thisIsAuthorizedOnValidation
            }
            """);

        // assert
        Snapshot
            .Create()
            .Add(result)
            .MatchInline(
                """
                {
                  "errors": [
                    {
                      "message": "The current user is not authorized to access this resource.",
                      "extensions": {
                        "code": "AUTH_NOT_AUTHORIZED"
                      }
                    }
                  ]
                }
                """);

        Assert.NotNull(result.ContextData);
        Assert.True(result.ContextData!.TryGetValue(HttpStatusCode, out var value));
        Assert.Equal(401, value);
    }

    [Fact]
    public async Task Authorize_Schema_Field()
    {
        // arrange
        var handler = new AuthHandler(
            resolver: (_, _) => AuthorizeResult.Allowed,
            validation: (_, d) => d.Policy.EqualsOrdinal("READ_INTRO")
                ? AuthorizeResult.NotAllowed
                : AuthorizeResult.Allowed);
        var services = CreateServices(
            handler,
            options =>
            {
                options.ConfigureSchemaField =
                    descriptor =>
                    {
                        descriptor.Authorize("READ_INTRO", ApplyPolicy.Validation);
                    };
            });
        var executor = await services.GetRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              __schema {
                description
              }
            }
            """);

        // assert
        Snapshot
            .Create()
            .Add(result)
            .MatchInline(
                """
                {
                  "errors": [
                    {
                      "message": "The current user is not authorized to access this resource.",
                      "extensions": {
                        "code": "AUTH_NOT_AUTHORIZED"
                      }
                    }
                  ]
                }
                """);

        Assert.NotNull(result.ContextData);
        Assert.True(result.ContextData!.TryGetValue(HttpStatusCode, out var value));
        Assert.Equal(401, value);
    }

    [Fact]
    public async Task Authorize_Type_Field()
    {
        // arrange
        var handler = new AuthHandler(
            resolver: (_, _) => AuthorizeResult.Allowed,
            validation: (_, d) => d.Policy.EqualsOrdinal("READ_INTRO")
                ? AuthorizeResult.NotAllowed
                : AuthorizeResult.Allowed);
        var services = CreateServices(
            handler,
            options =>
            {
                options.ConfigureTypeField =
                    descriptor =>
                    {
                        descriptor.Authorize("READ_INTRO", ApplyPolicy.Validation);
                    };
            });
        var executor = await services.GetRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              __type(name: "Query") {
                name
              }
            }
            """);

        // assert
        Snapshot
            .Create()
            .Add(result)
            .MatchInline(
                """
                {
                  "errors": [
                    {
                      "message": "The current user is not authorized to access this resource.",
                      "extensions": {
                        "code": "AUTH_NOT_AUTHORIZED"
                      }
                    }
                  ]
                }
                """);

        Assert.NotNull(result.ContextData);
        Assert.True(result.ContextData!.TryGetValue(HttpStatusCode, out var value));
        Assert.Equal(401, value);
    }

    [Fact]
    public async Task Authorize_Node_Field()
    {
        // arrange
        var handler = new AuthHandler(
            resolver: (_, _) => AuthorizeResult.Allowed,
            validation: (_, d) => d.Policy.EqualsOrdinal("READ_NODE")
                ? AuthorizeResult.NotAllowed
                : AuthorizeResult.Allowed);
        var services = CreateServices(
            handler,
            options =>
            {
                options.ConfigureNodeFields =
                    descriptor =>
                    {
                        descriptor.Authorize("READ_NODE", ApplyPolicy.Validation);
                    };
            });
        var executor = await services.GetRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              node(id: "abc") {
                __typename
              }
            }
            """);

        // assert
        Snapshot
            .Create()
            .Add(result)
            .MatchInline(
                """
                {
                  "errors": [
                    {
                      "message": "The current user is not authorized to access this resource.",
                      "extensions": {
                        "code": "AUTH_NOT_AUTHORIZED"
                      }
                    }
                  ]
                }
                """);

        Assert.NotNull(result.ContextData);
        Assert.True(result.ContextData!.TryGetValue(HttpStatusCode, out var value));
        Assert.Equal(401, value);
    }

    [Fact]
    public async Task Authorize_Node_Field_Inferred()
    {
        // arrange
        var handler = new AuthHandler(
            resolver: (_, d) => d.Policy.EqualsOrdinal("READ_PERSON")
                ? AuthorizeResult.NotAllowed
                : AuthorizeResult.Allowed,
            validation: (_, _) => AuthorizeResult.Allowed);
        var services = CreateServices(handler);
        var executor = await services.GetRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              node(id: "UGVyc29uCmRhYmM=") {
                __typename
              }
            }
            """);

        // assert
        Snapshot
            .Create()
            .Add(result)
            .MatchInline(
                """
                {
                  "errors": [
                    {
                      "message": "The current user is not authorized to access this resource.",
                      "locations": [
                        {
                          "line": 2,
                          "column": 3
                        }
                      ],
                      "path": [
                        "node"
                      ],
                      "extensions": {
                        "code": "AUTH_NOT_AUTHORIZED"
                      }
                    }
                  ],
                  "data": {
                    "node": null
                  }
                }
                """);
    }

    [Fact]
    public async Task Authorize_Node_Field_Inferred_Explicit_NodeResolver()
    {
        // arrange
        var handler = new AuthHandler(
            resolver: (_, d) => d.Policy.EqualsOrdinal("READ_STREET")
                ? AuthorizeResult.NotAllowed
                : AuthorizeResult.Allowed,
            validation: (_, _) => AuthorizeResult.Allowed);
        var services = CreateServices(handler);
        var executor = await services.GetRequestExecutorAsync();
        var idSerializer = new IdSerializer();
        var id = idSerializer.Serialize("Street", 1);

        // act
        var result = await executor.ExecuteAsync(
            QueryRequestBuilder.New()
                .SetQuery(
                    """
                    query($id: ID!) {
                      node(id: $id) {
                        __typename
                      }
                    }
                    """)
                .SetVariableValue("id", id)
                .Create());

        // assert
        Snapshot
            .Create()
            .Add(result)
            .MatchInline(
                """
                {
                  "errors": [
                    {
                      "message": "The current user is not authorized to access this resource.",
                      "locations": [
                        {
                          "line": 2,
                          "column": 3
                        }
                      ],
                      "path": [
                        "node"
                      ],
                      "extensions": {
                        "code": "AUTH_NOT_AUTHORIZED"
                      }
                    }
                  ],
                  "data": {
                    "node": null
                  }
                }
                """);
    }

    [Fact]
    public async Task Authorize_Node_Field_Inferred_Explicit_NodeResolver_TypePolicy()
    {
        // arrange
        var handler = new AuthHandler(
            resolver: (_, d) =>
                d.Policy.EqualsOrdinal("READ_STREET_ON_TYPE")
                    ? AuthorizeResult.NotAllowed
                    : AuthorizeResult.Allowed,
            validation: (_, _) => AuthorizeResult.Allowed);
        var services = CreateServices(handler);
        var executor = await services.GetRequestExecutorAsync();
        var idSerializer = new IdSerializer();
        var id = idSerializer.Serialize("Street", 1);

        // act
        var result = await executor.ExecuteAsync(
            QueryRequestBuilder.New()
                .SetQuery(
                    """
                    query($id: ID!) {
                      node(id: $id) {
                        __typename
                      }
                    }
                    """)
                .SetVariableValue("id", id)
                .Create());

        // assert
        Snapshot
            .Create()
            .Add(result)
            .MatchInline(
                """
                {
                  "errors": [
                    {
                      "message": "The current user is not authorized to access this resource.",
                      "locations": [
                        {
                          "line": 2,
                          "column": 3
                        }
                      ],
                      "path": [
                        "node"
                      ],
                      "extensions": {
                        "code": "AUTH_NOT_AUTHORIZED"
                      }
                    }
                  ],
                  "data": {
                    "node": null
                  }
                }
                """);
    }

    [Fact]
    public async Task Authorize_Nodes_Field()
    {
        // arrange
        var handler = new AuthHandler(
            resolver: (_, _) => AuthorizeResult.Allowed,
            validation: (_, d) => d.Policy.EqualsOrdinal("READ_NODE")
                ? AuthorizeResult.NotAllowed
                : AuthorizeResult.Allowed);
        var services = CreateServices(
            handler,
            options =>
            {
                options.ConfigureNodeFields =
                    descriptor =>
                    {
                        descriptor.Authorize("READ_NODE", ApplyPolicy.Validation);
                    };
            });
        var executor = await services.GetRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              nodes(ids: "abc") {
                __typename
              }
            }
            """);

        // assert
        Snapshot
            .Create()
            .Add(result)
            .MatchInline(
                """
                {
                  "errors": [
                    {
                      "message": "The current user is not authorized to access this resource.",
                      "extensions": {
                        "code": "AUTH_NOT_AUTHORIZED"
                      }
                    }
                  ]
                }
                """);

        Assert.NotNull(result.ContextData);
        Assert.True(result.ContextData!.TryGetValue(HttpStatusCode, out var value));
        Assert.Equal(401, value);
    }

    [Theory]
    [InlineData("query($id: ID!) { node(id: $id) { __typename } }", false, "/node")]
    [InlineData("query($id: [ID!]!) { nodes(ids: $id) { __typename } }", true, "/nodes[0]")]
    public async Task Node_Should_ApplyQueryTypePolicy_When_NodeTypeHasNoPolicy(
        string document,
        bool isList,
        string expectedPath)
    {
        // arrange
        var handler = new AuthHandler(
            resolver: (_, d) => d.Policy.EqualsOrdinal("QUERY2")
                ? AuthorizeResult.NotAllowed
                : AuthorizeResult.Allowed,
            validation: (_, _) => AuthorizeResult.Allowed);
        var services = CreateServices(handler);
        var executor = await services.GetRequestExecutorAsync();
        var id = Convert.ToBase64String("BlogPage\nd1"u8);

        // act
        var result = await executor.ExecuteAsync(
            builder =>
                builder
                    .SetQuery(document)
                    .SetVariableValues(new Dictionary<string, object?>
                    {
                        { "id", isList ? new List<string> { id } : id }
                    }));

        // assert
        var error = Assert.Single(result.ExpectQueryResult().Errors!);
        Assert.Equal(ErrorCodes.Authentication.NotAuthorized, error.Code);
        Assert.Equal(expectedPath, error.Path?.ToString());
    }

    [Theory]
    [InlineData("query($id: ID!) { person(id: $id) { __typename } }", "Person\ndabc")]
    [InlineData("query($id: ID!) { node(id: $id) { __typename } }", "Person\ndabc")]
    [InlineData("query($id: ID!) { node(id: $id) { __typename } }", "BlogPage\nd1")]
    public async Task Node_Should_ApplyQueryTypePolicyOnce_When_NodeIsResolved(
        string document,
        string id)
    {
        // arrange
        var count = 0;
        var handler = new AuthHandler(
            resolver: (_, d) =>
            {
                if (d.Policy.EqualsOrdinal("QUERY2"))
                {
                    Interlocked.Increment(ref count);
                }

                return AuthorizeResult.Allowed;
            },
            validation: (_, _) => AuthorizeResult.Allowed);
        var services = CreateServices(handler);
        var executor = await services.GetRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            builder =>
                builder
                    .SetQuery(document)
                    .SetVariableValues(new Dictionary<string, object?>
                    {
                        { "id", Convert.ToBase64String(Encoding.UTF8.GetBytes(id)) }
                    }));

        // assert
        Assert.Null(result.ExpectQueryResult().Errors);
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task Skip_Authorize_On_Node_Field()
    {
        // arrange
        var handler = new AuthHandler(
            resolver: (_, _) => AuthorizeResult.Allowed,
            validation: (_, d) => d.Policy.EqualsOrdinal("READ_NODE")
                ? AuthorizeResult.NotAllowed
                : AuthorizeResult.Allowed);
        var services = CreateServices(
            handler,
            options =>
            {
                options.ConfigureNodeFields =
                    descriptor =>
                    {
                        descriptor.Authorize("READ_NODE", ApplyPolicy.Validation);
                    };
            });
        var executor = await services.GetRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              nodes(ids: "abc") {
                __typename
              }
            }
            """);

        // assert
        Snapshot
            .Create()
            .Add(result)
            .MatchInline(
                """
                {
                  "errors": [
                    {
                      "message": "The current user is not authorized to access this resource.",
                      "extensions": {
                        "code": "AUTH_NOT_AUTHORIZED"
                      }
                    }
                  ]
                }
                """);

        Assert.NotNull(result.ContextData);
        Assert.True(result.ContextData!.TryGetValue(HttpStatusCode, out var value));
        Assert.Equal(401, value);
    }

    [Fact]
    public async Task Assert_UserState_Exists()
    {
        // arrange
        var handler = new AuthHandler(
            resolver: (ctx, _)
                => ctx.ContextData.ContainsKey(WellKnownContextData.UserState)
                    ? AuthorizeResult.Allowed
                    : AuthorizeResult.NotAllowed,
            validation: (ctx, _)
                => ctx.ContextData.ContainsKey(WellKnownContextData.UserState)
                    ? AuthorizeResult.Allowed
                    : AuthorizeResult.NotAllowed);

        var services = CreateServices(
            handler,
            options =>
            {
                options.ConfigureNodeFields =
                    descriptor =>
                    {
                        descriptor.Authorize("READ_NODE");
                    };
            });

        var executor = await services.GetRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            builder =>
                builder
                    .SetQuery(
                        """
                        {
                          nodes(ids: "abc") {
                            __typename
                          }
                        }
                        """)
                    .SetUser(new ClaimsPrincipal()));

        // assert
        Snapshot
            .Create()
            .Add(result)
            .MatchInline(
                """
                {
                  "errors": [
                    {
                      "message": "Unable to decode the id string.",
                      "extensions": {
                        "operationStatus": "InvalidData",
                        "originalValue": "abc"
                      }
                    }
                  ],
                  "data": null
                }
                """);
    }

    [Fact]
    public async Task Skip_After_Validation_For_Null()
    {
        // arrange
        var handler = new AuthHandler(
            resolver: (_, p)
                => p.Policy.EnsureGraphQLName().EqualsOrdinal("NULL")
                    ? AuthorizeResult.NotAllowed
                    : AuthorizeResult.Allowed,
            validation: (_, _)
                => AuthorizeResult.Allowed);

        var services = CreateServices(handler);

        var executor = await services.GetRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            builder =>
                builder
                    .SetQuery(
                        """
                        {
                          null
                        }
                        """)
                    .SetUser(new ClaimsPrincipal()));

        // assert
        Snapshot
            .Create()
            .Add(result)
            .MatchInline(
                """
                {
                  "data": {
                    "null": null
                  }
                }
                """);
    }

    private static IServiceProvider CreateServices(
        IAuthorizationHandler handler,
        Action<AuthorizationOptions>? configure = null)
        => new ServiceCollection()
            .AddGraphQLServer()
            .AddQueryType<Query>()
            .AddUnionType<ICityOrStreet>()
            .AddType<Street>()
            .AddTypeExtension(typeof(StreetExtensions))
            .AddType<City>()
            .AddType<BlogPage>()
            .AddGlobalObjectIdentification()
            .AddAuthorizationHandler(_ => handler)
            .ModifyAuthorizationOptions(configure ?? (_ => { }))
            .Services
            .BuildServiceProvider();

    [FooDirective]
    [Authorize("QUERY", ApplyPolicy.Validation)]
    [Authorize("QUERY2", ApplyPolicy.BeforeResolver)]
    public sealed class Query
    {
        [Authorize("NULL", ApplyPolicy.AfterResolver)]
        public string? Null() => null;

        [NodeResolver]
        public Person? GetPerson(string id)
            => new(id, "Joe");

        [AllowAnonymous]
        public Person? GetPerson2(string id)
            => new(id, "Joe");

        public ICityOrStreet? GetCityOrStreet(bool street)
            => street
                ? new Street("Somewhere")
                : new City("Else");

        [Authorize("READ_AUTH", ApplyPolicy.AfterResolver)]
        public bool? ThisIsAuthorized() => true;

        [Authorize("READ_AUTH", ApplyPolicy.Validation)]
        public bool? ThisIsAuthorizedOnValidation() => true;

        [ID(nameof(Person))]
        public string Test() => "abc";
    }

    [Authorize("READ_PERSON", ApplyPolicy.AfterResolver)]
    public sealed record Person(string Id, string? Name);

    [Authorize("READ_STREET_ON_TYPE", ApplyPolicy.BeforeResolver)]
    public sealed record Street(string? Value) : ICityOrStreet;

    [Authorize("READ_CITY", Apply = ApplyPolicy.AfterResolver)]
    public sealed record City(string? Value) : ICityOrStreet;

    [UnionType]
    public interface ICityOrStreet;

    [Node]
    public sealed record BlogPage(string Id)
    {
        [NodeResolver]
        public static BlogPage GetBlogPageById(string id)
            => new(id);
    }

    [Node]
    [ExtendObjectType<Street>]
    public static class StreetExtensions
    {
        public static int Id => 1;

        [NodeResolver]
        [Authorize("READ_STREET", ApplyPolicy.BeforeResolver)]
        public static ValueTask<Street> GetStreetById(int id)
            => new(new Street($"abc_{id}"));
    }

    private sealed class AuthHandler : IAuthorizationHandler
    {
        private readonly Func<IMiddlewareContext, AuthorizeDirective, AuthorizeResult> _resolver;

        private readonly Func<AuthorizationContext, AuthorizeDirective, AuthorizeResult>
            _validation;

        public AuthHandler(AuthorizeResult result)
        {
            _resolver = (_, _) => result;
            _validation = (_, _) => result;
        }

        public AuthHandler(AuthorizeResult resolver, AuthorizeResult validation)
        {
            _resolver = (_, _) => resolver;
            _validation = (_, _) => validation;
        }

        public AuthHandler(
            Func<IMiddlewareContext, AuthorizeDirective, AuthorizeResult> resolver,
            Func<AuthorizationContext, AuthorizeDirective, AuthorizeResult> validation)
        {
            _resolver = resolver;
            _validation = validation;
        }

        public ValueTask<AuthorizeResult> AuthorizeAsync(
            IMiddlewareContext context,
            AuthorizeDirective directive,
            CancellationToken cancellationToken = default)
            => new(_resolver(context, directive));

        public ValueTask<AuthorizeResult> AuthorizeAsync(
            AuthorizationContext context,
            IReadOnlyList<AuthorizeDirective> directives,
            CancellationToken cancellationToken = default)
        {
            foreach (var directive in directives)
            {
                var result = _validation(context, directive);

                if (result is not AuthorizeResult.Allowed)
                {
                    return new(result);
                }
            }

            return new(AuthorizeResult.Allowed);
        }
    }

    private sealed class AuthHandler2 : IAuthorizationHandler
    {
        private readonly Stack<AuthorizeResult> _results;

        public AuthHandler2(Stack<AuthorizeResult> results)
        {
            _results = results;
        }

        public ValueTask<AuthorizeResult> AuthorizeAsync(
            IMiddlewareContext context,
            AuthorizeDirective directive,
            CancellationToken cancellationToken = default)
            => new(AuthorizeResult.Allowed);

        public ValueTask<AuthorizeResult> AuthorizeAsync(
            AuthorizationContext context,
            IReadOnlyList<AuthorizeDirective> directives,
            CancellationToken cancellationToken = default)
            => new(_results.Pop());
    }

    [DirectiveType(DirectiveLocation.Object)]
    public sealed class FooDirective;

    public sealed class FooDirectiveAttribute : ObjectTypeDescriptorAttribute
    {
        protected override void OnConfigure(
            IDescriptorContext context,
            IObjectTypeDescriptor descriptor,
            Type type)
            => descriptor.Directive(new FooDirective());
    }

    [Fact]
    public async Task Ensure_Authorization_Works_On_Subscription()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType(c => c.Field("n").Resolve("b"))
                .AddSubscriptionType<Subscription>()
                .AddInMemorySubscriptions()
                .AddAuthorizationHandler<MockAuth>()
                .ExecuteRequestAsync("subscription { onFoo }");

        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The current user is not authorized to access this resource.",
                  "extensions": {
                    "code": "AUTH_NOT_AUTHORIZED"
                  }
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData(
        "query($id: ID!) { node(id: $id) { ... on Account { name } } }",
        "Account\nd1")]
    [InlineData(
        "query($id: ID!) { nodes(ids: [$id]) { ... on Account { name } } }",
        "Account\nd1")]
    [InlineData(
        "query($id: ID!) { node(id: $id) { ... on Contract { title } } }",
        "Contract\nd1")]
    [InlineData(
        "query($id: ID!) { nodes(ids: [$id]) { ... on Contract { title } } }",
        "Contract\nd1")]
    [InlineData(
        "query($id: ID!) { account(id: $id) { name } }",
        "Account\nd1")]
    [InlineData(
        "query($id: ID!) { node(id: $id) { ... on Branch { city } } }",
        "Branch\nd1")]
    public async Task Node_Should_RefuseRequest_When_NodeResolverHasValidationPolicy(
        string document,
        string id)
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQLServer()
            .AddQueryType<AccountQuery>()
            .AddType<Contract>()
            .AddType<Branch>()
            .AddGlobalObjectIdentification()
            .AddAuthorizationHandler(_ => new AuthHandler(AuthorizeResult.NotAllowed))
            .BuildRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            QueryRequestBuilder.New()
                .SetQuery(document)
                .SetVariableValues(
                    new Dictionary<string, object?>
                    {
                        { "id", Convert.ToBase64String(Encoding.UTF8.GetBytes(id)) }
                    })
                .Create());

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The current user is not authorized to access this resource.",
                  "extensions": {
                    "code": "AUTH_NOT_AUTHORIZED"
                  }
                }
              ]
            }
            """);
        Assert.NotNull(result.ContextData);
        Assert.True(result.ContextData!.TryGetValue(HttpStatusCode, out var value));
        Assert.Equal(401, value);
    }

    [Theory]
    [InlineData("query($id: ID!) { node(id: $id) { ... on Contract { title } } }")]
    [InlineData("query($id: ID!) { nodes(ids: [$id]) { ... on Contract { title } } }")]
    public async Task Node_Should_RefuseRequest_When_NodeResolverHasOnlyValidationPolicy(
        string document)
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQLServer()
            .AddQueryType<PublicQuery>()
            .AddType<Contract>()
            .AddGlobalObjectIdentification()
            .AddAuthorizationHandler(_ => new AuthHandler(AuthorizeResult.NotAllowed))
            .BuildRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            QueryRequestBuilder.New()
                .SetQuery(document)
                .SetVariableValues(
                    new Dictionary<string, object?>
                    {
                        { "id", Convert.ToBase64String("Contract\nd1"u8) }
                    })
                .Create());

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The current user is not authorized to access this resource.",
                  "extensions": {
                    "code": "AUTH_NOT_AUTHORIZED"
                  }
                }
              ]
            }
            """);
        Assert.NotNull(result.ContextData);
        Assert.True(result.ContextData!.TryGetValue(HttpStatusCode, out var value));
        Assert.Equal(401, value);
    }

    [Fact]
    public async Task Node_Should_RefuseRequest_When_PoliciesAreReadFromCache()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQLServer()
            .AddQueryType<AccountQuery>()
            .AddType<Contract>()
            .AddGlobalObjectIdentification()
            .AddAuthorizationHandler(_ => new AuthHandler(AuthorizeResult.NotAllowed))
            .BuildRequestExecutorAsync();
        var request = QueryRequestBuilder.New()
            .SetQuery("query($id: ID!) { node(id: $id) { ... on Account { name } } }")
            .SetVariableValues(
                new Dictionary<string, object?>
                {
                    { "id", Convert.ToBase64String("Account\nd1"u8) }
                })
            .Create();

        // act
        var first = await executor.ExecuteAsync(request);
        var second = await executor.ExecuteAsync(request);

        // assert
        first.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The current user is not authorized to access this resource.",
                  "extensions": {
                    "code": "AUTH_NOT_AUTHORIZED"
                  }
                }
              ]
            }
            """);
        second.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The current user is not authorized to access this resource.",
                  "extensions": {
                    "code": "AUTH_NOT_AUTHORIZED"
                  }
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task Node_Should_RefuseRequest_When_SelectedOnInterfaceOfQueryType()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQLServer()
            .AddQueryType<AccountQuery>(d => d.Implements(new NamedTypeNode("Root")))
            .AddInterfaceType(
                d => d
                    .Name("Root")
                    .Field("node")
                    .Type(new NamedTypeNode("Node"))
                    .Argument("id", a => a.Type(new NonNullTypeNode(new NamedTypeNode("ID")))))
            .AddType<Contract>()
            .AddGlobalObjectIdentification()
            .AddAuthorizationHandler(_ => new AuthHandler(AuthorizeResult.NotAllowed))
            .BuildRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            QueryRequestBuilder.New()
                .SetQuery(
                    "query($id: ID!) { ... on Root { node(id: $id) { ... on Account { name } } } }")
                .SetVariableValues(
                    new Dictionary<string, object?>
                    {
                        { "id", Convert.ToBase64String("Account\nd1"u8) }
                    })
                .Create());

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The current user is not authorized to access this resource.",
                  "extensions": {
                    "code": "AUTH_NOT_AUTHORIZED"
                  }
                }
              ]
            }
            """);
        Assert.NotNull(result.ContextData);
        Assert.True(result.ContextData!.TryGetValue(HttpStatusCode, out var value));
        Assert.Equal(401, value);
    }

    [Fact]
    public async Task Node_Should_ReturnNodes_When_ValidationPoliciesAreSatisfied()
    {
        // arrange
        var policies = new List<string?>();
        var handler = new AuthHandler(
            resolver: (_, _) => AuthorizeResult.Allowed,
            validation: (_, directive) =>
            {
                policies.Add(directive.Policy);
                return AuthorizeResult.Allowed;
            });
        var executor = await new ServiceCollection()
            .AddGraphQLServer()
            .AddQueryType<AccountQuery>()
            .AddType<Contract>()
            .AddGlobalObjectIdentification()
            .AddAuthorizationHandler(_ => handler)
            .BuildRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            QueryRequestBuilder.New()
                .SetQuery(
                    """
                    query($a: ID!, $c: ID!) {
                      account: node(id: $a) { ... on Account { name } }
                      contract: node(id: $c) { ... on Contract { title } }
                    }
                    """)
                .SetVariableValues(
                    new Dictionary<string, object?>
                    {
                        { "a", Convert.ToBase64String("Account\nd1"u8) },
                        { "c", Convert.ToBase64String("Contract\nd1"u8) }
                    })
                .Create());

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "account": {
                  "name": "Main account"
                },
                "contract": {
                  "title": "Service contract"
                }
              }
            }
            """);
        Assert.Collection(
            policies.OrderBy(p => p),
            p => Assert.Equal("READ_ACCOUNT", p),
            p => Assert.Equal("READ_CONTRACT", p));
    }

    [Theory]
    [InlineData("{ employee { salary } }")]
    [InlineData("{ employee { ... on Employee { salary } } }")]
    [InlineData("{ employee { ... on IEmployee { salary } } }")]
    [InlineData("{ employee { ...f } } fragment f on IEmployee { salary }")]
    [InlineData("{ manager { ... on IEmployee { salary } } }")]
    [InlineData("{ staff { name salary } }")]
    public async Task InterfaceField_Should_RefuseRequest_When_ImplementationHasValidationPolicy(
        string document)
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQLServer()
            .AddQueryType<EmployeeQuery>()
            .AddType<Employee>()
            .AddType<Contractor>()
            .AddAuthorizationHandler(_ => new AuthHandler(AuthorizeResult.NotAllowed))
            .BuildRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(document);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The current user is not authorized to access this resource.",
                  "extensions": {
                    "code": "AUTH_NOT_AUTHORIZED"
                  }
                }
              ]
            }
            """);
        Assert.NotNull(result.ContextData);
        Assert.True(result.ContextData!.TryGetValue(HttpStatusCode, out var value));
        Assert.Equal(401, value);
    }

    [Fact]
    public async Task InterfaceField_Should_ReturnData_When_FieldHasNoValidationPolicy()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQLServer()
            .AddQueryType<EmployeeQuery>()
            .AddType<Employee>()
            .AddType<Contractor>()
            .AddAuthorizationHandler(_ => new AuthHandler(AuthorizeResult.NotAllowed))
            .BuildRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync("{ employee { name } }");

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "employee": {
                  "name": "Ada"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task InterfaceField_Should_ReturnData_When_SelectedOnImplementationWithoutPolicy()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQLServer()
            .AddQueryType<EmployeeQuery>()
            .AddType<Employee>()
            .AddType<Contractor>()
            .AddAuthorizationHandler(_ => new AuthHandler(AuthorizeResult.NotAllowed))
            .BuildRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            "{ staff { name ... on Contractor { salary } } }");

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "staff": [
                  {
                    "name": "Ada"
                  },
                  {
                    "name": "Linus",
                    "salary": "500"
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task InterfaceField_Should_ReturnData_When_ValidationPolicyIsSatisfied()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQLServer()
            .AddQueryType<EmployeeQuery>()
            .AddType<Employee>()
            .AddType<Contractor>()
            .AddAuthorizationHandler(_ => new AuthHandler(AuthorizeResult.Allowed))
            .BuildRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync("{ staff { name salary } }");

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "staff": [
                  {
                    "name": "Ada",
                    "salary": "1000"
                  },
                  {
                    "name": "Linus",
                    "salary": "500"
                  }
                ]
              }
            }
            """);
    }

    public class Subscription
    {
        [Authorize(Apply = ApplyPolicy.Validation)]
        [Subscribe]
        [Topic("Foo")]
        public string OnFoo([EventMessage] string message) => message;
    }

    public sealed class MockAuth : IAuthorizationHandler
    {
        public ValueTask<AuthorizeResult> AuthorizeAsync(
            IMiddlewareContext context,
            AuthorizeDirective directive,
            CancellationToken cancellationToken = default)
            => new(AuthorizeResult.NotAllowed);

        public ValueTask<AuthorizeResult> AuthorizeAsync(
            AuthorizationContext context,
            IReadOnlyList<AuthorizeDirective> directives,
            CancellationToken cancellationToken = default)
            => new(AuthorizeResult.NotAllowed);
    }

    public sealed class AccountQuery
    {
        [NodeResolver]
        [Authorize("READ_ACCOUNT", ApplyPolicy.Validation)]
        public Account GetAccount(string id) => new(id, "Main account");
    }

    public sealed class PublicQuery
    {
        public string GetGreeting() => "Hello";
    }

    public sealed record Account(string Id, string Name);

    [Node]
    public sealed record Contract(string Id, string Title)
    {
        [NodeResolver]
        [Authorize("READ_CONTRACT", ApplyPolicy.Validation)]
        public static Contract GetContractById(string id) => new(id, "Service contract");
    }

    [Node]
    public sealed record Branch(string Id, string City)
    {
        [NodeResolver]
        public static Branch GetBranchById(string id) => new(id, "Zurich");
    }

    public sealed class EmployeeQuery
    {
        public IEmployee GetEmployee() => new Employee("Ada", "1000");

        public Employee GetManager() => new("Grace", "2000");

        public IEmployee[] GetStaff()
            => [new Employee("Ada", "1000"), new Contractor("Linus", "500")];
    }

    public interface IEmployee
    {
        string Name { get; }

        string Salary { get; }
    }

    public sealed class Employee(string name, string salary) : IEmployee
    {
        public string Name => name;

        [Authorize(Apply = ApplyPolicy.Validation)]
        public string Salary => salary;
    }

    public sealed class Contractor(string name, string salary) : IEmployee
    {
        public string Name => name;

        public string Salary => salary;
    }
}
