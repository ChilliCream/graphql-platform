using System.Text.Json;
using CookieCrumble;
using HotChocolate;
using HotChocolate.Execution;
using HotChocolate.Language;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.HotChocolate.Tests;

/// <summary>
/// Tests that everything behind the resolver gets the value of the step, for members of a <c>[QueryType]</c> class and
/// for <c>[Query]</c> methods.
/// </summary>
public sealed class ResolverResultTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private const string Steps =
        """
        using System;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;

        namespace Board;

        public sealed record Project(int Id, string Name);

        public sealed record ProjectNotFound(int Id);

        [Step]
        public readonly partial record struct GetProjectById(int Id)
        {
            private Result<Project> Execute()
                => Id is 1 or 2 ? Ok(new Project(Id, Id is 1 ? "Launch" : "Archive")) : Error(new ProjectNotFound(Id));
        }

        [Step]
        public readonly partial record struct GetProjectNumber(int Id)
        {
            private Result<int> Execute() => Id is 1 or 2 ? Ok(Id) : Error(new ProjectNotFound(Id));
        }

        [Step]
        public readonly partial record struct GetProjectNumbers
        {
            private List<int> Execute() => [1, 2];
        }

        [Step]
        public readonly partial record struct GetProjects
        {
            private List<Project> Execute() => [new(1, "Launch"), new(2, "Archive"), new(3, "Plan")];
        }

        [Step]
        public readonly partial record struct WaitForever
        {
            private async Task<int> Execute(
                TaskCompletionSource<CancellationToken> started,
                CancellationToken cancellationToken)
            {
                started.SetResult(cancellationToken);
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return 1;
            }
        }
        """;

    private const string Attributes =
        """
        using System;
        using System.Reflection;
        using HotChocolate.Types;
        using HotChocolate.Types.Descriptors;

        namespace Board;

        [AttributeUsage(AttributeTargets.Method)]
        public sealed class FormatNameAttribute : ObjectFieldDescriptorAttribute
        {
            protected override void OnConfigure(
                IDescriptorContext context,
                IObjectFieldDescriptor descriptor,
                MemberInfo? member)
                => descriptor.Extend().Configuration.FormatterConfigurations.Add(
                    new(static (_, result) => result is null ? null : ((Project)result).Name));
        }

        [AttributeUsage(AttributeTargets.Method)]
        public sealed class AddResultTypeAttribute : ObjectFieldDescriptorAttribute
        {
            protected override void OnConfigure(
                IDescriptorContext context,
                IObjectFieldDescriptor descriptor,
                MemberInfo? member)
                => descriptor.Use(static next => async context =>
                {
                    await next(context);
                    context.Result = context.Result is Project project
                        ? project with { Name = $"{project.Name} {context.Result.GetType().Name}" }
                        : context.Result;
                });
        }
        """;

    [Theory]
    [InlineData("[QueryType]")]
    [InlineData("[Query]")]
    public async Task Execute_Should_RoundTripId_When_ResolverHasIdAttribute(string attribute)
    {
        // arrange
        var cancellationToken = TestContext.Current.CancellationToken;
        var executor = await CreateExecutorAsync(
            attribute,
            "[ID<Project>] public static GetProjectNumber GetProjectId(int number) => new(number);",
            "public static GetProjectById GetProject([ID<Project>] int id) => new(id);");

        // act
        var idResult = await executor.ExecuteAsync("{ projectId(number: 2) }", cancellationToken);
        using var document = JsonDocument.Parse(idResult.ToJson());
        var id = document.RootElement.GetProperty("data").GetProperty("projectId").GetString();
        var projectResult = await executor.ExecuteAsync(
            $$"""{ project(id: "{{id}}") { id name } }""",
            cancellationToken);

        // assert
        Assert.Equal("UHJvamVjdDoy", id);
        executor.Schema.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query {
              projectId(number: Int!): ID!
              project(id: ID!): Project!
            }

            type Project {
              id: Int!
              name: String!
            }
            """);
        projectResult.MatchInlineSnapshot(
            """
            {
              "data": {
                "project": {
                  "id": 2,
                  "name": "Archive"
                }
              }
            }
            """);
    }

    [Theory]
    [InlineData("[QueryType]")]
    [InlineData("[Query]")]
    public async Task Execute_Should_PassValueToFormatter_When_AttributeAddsFormatter(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            attribute,
            "[FormatName] [GraphQLType<StringType>] public static GetProjectById GetProjectName(int id) => new(id);");

        // act
        var result = await executor.ExecuteAsync("{ projectName(id: 1) }", TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "projectName": "Launch"
              }
            }
            """);
    }

    [Theory]
    [InlineData("[QueryType]")]
    [InlineData("[Query]")]
    public async Task Execute_Should_PassValueToMiddleware_When_AttributeAddsMiddleware(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            attribute,
            "[AddResultType] public static GetProjectById GetProject(int id) => new(id);");

        // act
        var result = await executor.ExecuteAsync("{ project(id: 1) { name } }", TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "project": {
                  "name": "Launch Project"
                }
              }
            }
            """);
    }

    [Theory]
    [InlineData("[QueryType]")]
    [InlineData("[Query]")]
    public async Task Execute_Should_RunStep_When_ResolverIsAsync(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            attribute,
            "public static Task<GetProjectById> GetTaskProject(int id) => Task.FromResult(new GetProjectById(id));",
            "public static ValueTask<GetProjectById> GetValueTaskProject(int id) => new(new GetProjectById(id));",
            """
            [ID<Project>]
            public static async Task<GetProjectNumber> GetAsyncProjectId(int id, CancellationToken cancellationToken)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(1), cancellationToken);
                return new(id);
            }
            """);

        // act
        var result = await executor.ExecuteAsync(
            "{ taskProject(id: 1) { name } valueTaskProject(id: 2) { name } asyncProjectId(id: 1) }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "taskProject": {
                  "name": "Launch"
                },
                "valueTaskProject": {
                  "name": "Archive"
                },
                "asyncProjectId": "UHJvamVjdDox"
              }
            }
            """);
    }

    [Theory]
    [InlineData("[QueryType]")]
    [InlineData("[Query]")]
    public async Task Execute_Should_ReturnOneErrorPerField_When_StepFails(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            attribute,
            """
            [ID<Project>]
            [GraphQLType<IdType>]
            public static GetProjectNumber GetProjectId(int number) => new(number);
            """,
            """
            [AddResultType]
            [GraphQLType<ObjectType<Project>>]
            public static GetProjectById GetProject(int id) => new(id);
            """);

        // act
        var idResult = await executor.ExecuteAsync(
            "{ projectId(number: 3) }",
            TestContext.Current.CancellationToken);
        var projectResult = await executor.ExecuteAsync(
            "{ project(id: 3) { name } }",
            TestContext.Current.CancellationToken);

        // assert
        idResult.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The step failed.",
                  "path": [
                    "projectId"
                  ]
                }
              ],
              "data": {
                "projectId": null
              }
            }
            """);
        projectResult.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The step failed.",
                  "path": [
                    "project"
                  ]
                }
              ],
              "data": {
                "project": null
              }
            }
            """);
    }

    // Hot Chocolate runs the pure resolver of a field below another field, when it has one, in place of the resolver
    // that runs the step.
    [Theory]
    [InlineData("[QueryType]")]
    [InlineData("[Query]")]
    public async Task Execute_Should_RunStep_When_FieldIsBelowAnotherField(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            attribute,
            static services => services.AddGraphQL().AddTypeExtension(new ObjectTypeExtension(static descriptor =>
                descriptor
                    .Name("Query")
                    .Field("root")
                    .Type(new NamedTypeNode("Query"))
                    .Resolve(static _ => new object()))),
            "public static GetProjectNumber GetFirstNumber() => new(1);");

        // act
        var result = await executor.ExecuteAsync(
            "{ firstNumber root { firstNumber } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "firstNumber": 1,
                "root": {
                  "firstNumber": 1
                }
              }
            }
            """);
    }

    [Theory]
    [InlineData("[QueryType]")]
    [InlineData("[Query]")]
    public async Task Execute_Should_CancelStep_When_RequestIsCanceled(string attribute)
    {
        // arrange
        using var request = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var started = new TaskCompletionSource<CancellationToken>();
        var executor = await CreateExecutorAsync(
            attribute,
            services => services.AddSingleton(started),
            "public static WaitForever GetNumber() => new();");

        // act
        var execution = executor.ExecuteAsync("{ number }", request.Token);
        var stepToken = await started.Task.WaitAsync(s_timeout, TestContext.Current.CancellationToken);
        await request.CancelAsync();
        // The step waits forever when it does not get the token of the request.
        var result = await execution.WaitAsync(s_timeout, TestContext.Current.CancellationToken);

        // assert
        Assert.True(stepToken.IsCancellationRequested);
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The GraphQL request execution was canceled.",
                  "extensions": {
                    "code": "HC0049"
                  }
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData("[QueryType]")]
    [InlineData("[Query]")]
    public async Task Execute_Should_PageValue_When_ResolverHasPagingWithNodeType(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            attribute,
            "[UsePaging(typeof(ObjectType<Project>))] public static GetProjects GetAllProjects() => new();");

        // act
        var result = await executor.ExecuteAsync(
            "{ allProjects(first: 2) { nodes { name } pageInfo { hasNextPage } } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "allProjects": {
                  "nodes": [
                    {
                      "name": "Launch"
                    },
                    {
                      "name": "Archive"
                    }
                  ],
                  "pageInfo": {
                    "hasNextPage": true
                  }
                }
              }
            }
            """);
    }

    // Hot Chocolate completes the field of a [QueryType] member after its attributes, so there they see the step.
    [Fact]
    public async Task Execute_Should_InferTypeFromValue_When_QueryMethodHasAttributes()
    {
        // arrange
        var executor = await CreateExecutorAsync(
            "[Query]",
            "[ID<Project>] public static GetProjectNumbers GetProjectIds() => new();",
            "[UsePaging] public static GetProjects GetAllProjects() => new();");

        // act
        var result = await executor.ExecuteAsync(
            "{ projectIds allProjects(first: 1) { nodes { name } } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "projectIds": [
                  "UHJvamVjdDox",
                  "UHJvamVjdDoy"
                ],
                "allProjects": {
                  "nodes": [
                    {
                      "name": "Launch"
                    }
                  ]
                }
              }
            }
            """);
    }

    private static Task<IRequestExecutor> CreateExecutorAsync(string attribute, params string[] resolvers)
        => CreateExecutorAsync(attribute, static _ => { }, resolvers);

    private static async Task<IRequestExecutor> CreateExecutorAsync(
        string attribute,
        Action<IServiceCollection> configure,
        params string[] resolvers)
    {
        var code = GeneratedCode.Create(Steps, Attributes, CreateQueries(attribute, resolvers));
        var services = new ServiceCollection();
        services.AddFoam();
        configure(services);
        var builder = services.AddGraphQL().AddGlobalObjectIdentification(registerNodeInterface: false);
        code.AddTypes(builder, "BoardTypes");
        return await builder.BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);
    }

    private static string CreateQueries(string attribute, string[] resolvers)
    {
        const string usings =
            """
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Relay;

            namespace Board;

            """;
        return attribute is "[QueryType]"
            ? $"{usings}[QueryType] public static partial class Queries {{ {string.Join('\n', resolvers)} }}"
            : $"{usings}public static class Queries {{ [Query] {string.Join("\n[Query] ", resolvers)} }}";
    }
}
