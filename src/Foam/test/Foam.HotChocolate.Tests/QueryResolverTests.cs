using System.Text.Json;
using Board;
using CookieCrumble;
using Foam.HostingFixtures.Domain;
using HotChocolate;
using HotChocolate.Execution;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.HotChocolate.Tests;

public sealed class QueryResolverTests
{
    [Fact]
    public async Task BuildSchema_Should_ShowValuesOfSteps_When_ResolversReturnSteps()
    {
        // act
        var executor = await CreateExecutorAsync();

        // assert
        executor.Schema.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query {
              instanceProject(id: Int!): Project!
              project(id: Int!): Project!
              maybeProject(id: Int!): Project
              taskCount(projectId: Int!): Int
              allProjects: [Project!]!
              selectedProjects(ids: [Int!]!): [Project]!
              grid: [[Project]!]
              composedProject(id: Int!): Project!
              lateProject(id: Int!): Project!
              requestedProject(id: Int!): Project!
              preparedProject(id: Int!): Project!
              firstSession: String!
              secondSession: String!
              byGlobalId(id: ID!): Project!
              defaultProject(id: Int! = 2): Project!
              idText(name: String!): String
              upperCaseProject(id: Int!): Project!
              "The step is declared in a project that does not reference Hot Chocolate."
              currentPrice: Int!
              supplierNumber(id: Int!): Int!
              operationProject(id: Int!): Project!
              operationProjects(ids: [Int!]!): [Project]!
              upperCaseOperationProject(id: Int!): Project!
              operationByGlobalId(id: ID!): Project!
              operationIdText(name: String!): String
            }

            type Project {
              id: Int!
              name: String!
            }
            """);
    }

    [Fact]
    public async Task Execute_Should_RunStep_When_ResolverReturnsStep()
    {
        // arrange
        var executor = await CreateExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            "{ project(id: 1) { name } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "project": {
                  "name": "Launch"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Execute_Should_RunSteps_When_ValueTypesDiffer()
    {
        // arrange
        var executor = await CreateExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              maybeProject(id: 3) { name }
              tasks: taskCount(projectId: 1)
              noTasks: taskCount(projectId: 2)
              allProjects { name }
              selectedProjects(ids: [2, 3]) { name }
              grid { name }
              composedProject(id: 1) { name }
              currentPrice
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "maybeProject": null,
                "tasks": 3,
                "noTasks": null,
                "allProjects": [
                  {
                    "name": "Launch"
                  },
                  {
                    "name": "Archive"
                  }
                ],
                "selectedProjects": [
                  {
                    "name": "Archive"
                  },
                  null
                ],
                "grid": [
                  [
                    {
                      "name": "Launch"
                    },
                    null
                  ],
                  []
                ],
                "composedProject": {
                  "name": "Launch!"
                },
                "currentPrice": 1
              }
            }
            """);
    }

    [Fact]
    public async Task Execute_Should_RunStep_When_StepOrResolverWaits()
    {
        // arrange
        var executor = await CreateExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              lateProject(id: 1) { name }
              requestedProject(id: 1) { name }
              preparedProject(id: 1) { name }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "lateProject": {
                  "name": "Launch"
                },
                "requestedProject": {
                  "name": "Launch"
                },
                "preparedProject": {
                  "name": "Launch"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Execute_Should_RunStep_When_ResolverIsInstanceMemberOrQueryMethod()
    {
        // arrange
        var executor = await CreateExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              instanceProject(id: 1) { name }
              operationProject(id: 1) { name }
              operationProjects(ids: [1, 3]) { name }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "instanceProject": {
                  "name": "Launch"
                },
                "operationProject": {
                  "name": "Launch"
                },
                "operationProjects": [
                  {
                    "name": "Launch"
                  },
                  null
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task Execute_Should_KeepAttributesAndArguments_When_ResolverReturnsStep()
    {
        // arrange
        var executor = await CreateExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              byGlobalId(id: "UHJvamVjdDox") { name }
              defaultProject { name }
              idText(name: "a")
              operationByGlobalId(id: "UHJvamVjdDox") { name }
              operationIdText(name: "a")
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "byGlobalId": {
                  "name": "Launch"
                },
                "defaultProject": {
                  "name": "Archive"
                },
                "idText": "1",
                "operationByGlobalId": {
                  "name": "Launch"
                },
                "operationIdText": "1"
              }
            }
            """);
    }

    [Fact]
    public async Task Execute_Should_PassValueToMiddleware_When_AttributeAddsMiddleware()
    {
        // arrange
        var executor = await CreateExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            "{ upperCaseProject(id: 1) { name } upperCaseOperationProject(id: 1) { name } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "upperCaseProject": {
                  "name": "LAUNCH!"
                },
                "upperCaseOperationProject": {
                  "name": "LAUNCH!"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Execute_Should_RunStepInScopeOfField_When_StepNeedsScopedService()
    {
        // arrange
        var executor = await CreateExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            "{ firstSession secondSession }",
            TestContext.Current.CancellationToken);

        // assert
        using var document = JsonDocument.Parse(result.ToJson());
        var data = document.RootElement.GetProperty("data");
        Assert.NotEqual(data.GetProperty("firstSession").GetString(), data.GetProperty("secondSession").GetString());
    }

    [Fact]
    public async Task Execute_Should_ReturnError_When_StepFails()
    {
        // arrange
        var executor = await CreateExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            "{ project(id: 3) { name } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Project not found.",
                  "path": [
                    "project"
                  ],
                  "extensions": {
                    "code": "ProjectNotFound"
                  }
                }
              ],
              "data": null
            }
            """);
    }

    [Fact]
    public async Task Execute_Should_ReturnError_When_StepOfReferencedProjectFails()
    {
        // arrange
        var executor = await CreateExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            "{ supplierNumber(id: 7) }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Supplier 7 is not known.",
                  "path": [
                    "supplierNumber"
                  ],
                  "extensions": {
                    "code": "SupplierNotFound"
                  }
                }
              ],
              "data": null
            }
            """);
    }

    private static async Task<IRequestExecutor> CreateExecutorAsync()
    {
        var services = new ServiceCollection();
        services.AddFoam();

        return await services
            .AddSingleton<ProjectStore>()
            .AddSingleton<IPriceList, PriceList>()
            .AddScoped<Session>()
            .AddGraphQL()
            .AddTestsTypes()
            .AddGlobalObjectIdentification(registerNodeInterface: false)
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);
    }

    private sealed class PriceList : IPriceList;
}
