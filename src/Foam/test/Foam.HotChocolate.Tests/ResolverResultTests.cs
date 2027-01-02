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
public sealed partial class ResolverResultTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private const string Steps =
        """
        using System;
        using System.Collections.Generic;
        using System.Linq;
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
        public readonly partial record struct FindProjectNumber(string Name)
        {
            private int? Execute() => Name is "Launch" ? 1 : null;
        }

        [Step]
        public sealed partial record CountNumbers(int[] Numbers)
        {
            private int Execute() => Numbers.Length;
        }

        public sealed class ProjectRow
        {
            public int Id { get; set; }

            public string Name { get; set; } = "";
        }

        [Step]
        public readonly partial record struct GetProjectRows
        {
            private List<ProjectRow> Execute()
                =>
                [
                    new() { Id = 1, Name = "Launch" },
                    new() { Id = 2, Name = "Archive" },
                    new() { Id = 3, Name = "Plan" }
                ];
        }

        [Step]
        public readonly partial record struct StreamNumbers
        {
            private IAsyncEnumerable<int> Execute() => CountAsync();

            private static async IAsyncEnumerable<int> CountAsync()
            {
                yield return 1;
                await Task.Yield();
                yield return 2;
            }
        }

        [Step]
        public readonly partial record struct QueryNumbers
        {
            private IQueryable<int>? Execute() => new[] { 1, 2 }.AsQueryable();
        }

        [Step]
        public readonly partial record struct SelectNumbers
        {
            private global::HotChocolate.IExecutable<int> Execute()
                => global::HotChocolate.Executable.From(new[] { 1, 2 }.AsQueryable());
        }

        [Step]
        public readonly partial record struct QueryProjects
        {
            private IQueryable<Project> Execute()
                => new Project[] { new(1, "Launch"), new(2, "Archive"), new(3, "Plan") }.AsQueryable();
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
        using System.Collections.Generic;
        using System.Linq;
        using System.Reflection;
        using HotChocolate.Types;
        using HotChocolate.Types.Descriptors;

        namespace Board;

        [AttributeUsage(AttributeTargets.Method)]
        public sealed class TextAttribute : ObjectFieldDescriptorAttribute
        {
            protected override void OnConfigure(
                IDescriptorContext context,
                IObjectFieldDescriptor descriptor,
                MemberInfo? member)
                => descriptor.Type<StringType>();
        }

        [AttributeUsage(AttributeTargets.Method)]
        public sealed class AddIdToNameAttribute : ObjectFieldDescriptorAttribute
        {
            protected override void OnConfigure(
                IDescriptorContext context,
                IObjectFieldDescriptor descriptor,
                MemberInfo? member)
                => descriptor.Use(static next => async context =>
                {
                    await next(context);
                    context.Result = ((IEnumerable<ProjectRow>)context.Result!)
                        .Select(static row => new ProjectRow { Name = $"{row.Name} {row.Id}" })
                        .ToList();
                });
        }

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

        [AttributeUsage(AttributeTargets.Method)]
        public sealed class DescribeResultTypeAttribute : ObjectFieldDescriptorAttribute
        {
            protected override void OnConfigure(
                IDescriptorContext context,
                IObjectFieldDescriptor descriptor,
                MemberInfo? member)
                => descriptor.Extend().OnBeforeCreate(static configuration =>
                    configuration.Description = configuration.ResultType?.Name);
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
                  "message": "Project not found.",
                  "path": [
                    "projectId"
                  ],
                  "extensions": {
                    "code": "ProjectNotFound"
                  }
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
                  "message": "Project not found.",
                  "path": [
                    "project"
                  ],
                  "extensions": {
                    "code": "ProjectNotFound"
                  }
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

    [Theory]
    [InlineData("[QueryType]")]
    [InlineData("[Query]")]
    public async Task BuildSchema_Should_InferTypeFromValue_When_ResolverHasPaging(string attribute)
    {
        // act
        var executor = await CreateExecutorAsync(
            attribute,
            "[UsePaging] public static GetProjects GetAllProjects() => new();");

        // assert
        executor.Schema.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query {
              allProjects(
                "Returns the first _n_ elements from the list."
                first: Int
                "Returns the elements in the list that come after the specified cursor."
                after: String
                "Returns the last _n_ elements from the list."
                last: Int
                "Returns the elements in the list that come before the specified cursor."
                before: String
              ): AllProjectsConnection
            }

            "A connection to a list of items."
            type AllProjectsConnection {
              "Information to aid in pagination."
              pageInfo: PageInfo!
              "A list of edges."
              edges: [AllProjectsEdge!]
              "A flattened list of the nodes."
              nodes: [Project!]
            }

            "An edge in a connection."
            type AllProjectsEdge {
              "A cursor for use in pagination."
              cursor: String!
              "The item at the end of the edge."
              node: Project!
            }

            "Information about pagination in a connection."
            type PageInfo {
              "Indicates whether more edges exist following the set defined by the clients arguments."
              hasNextPage: Boolean!
              "Indicates whether more edges exist prior the set defined by the clients arguments."
              hasPreviousPage: Boolean!
              "When paginating backwards, the cursor to continue."
              startCursor: String
              "When paginating forwards, the cursor to continue."
              endCursor: String
            }

            type Project {
              id: Int!
              name: String!
            }
            """);
    }

    [Theory]
    [InlineData("[QueryType]")]
    [InlineData("[Query]")]
    public async Task Execute_Should_RoundTripIds_When_ValueIsListOrNullable(string attribute)
    {
        // arrange
        var cancellationToken = TestContext.Current.CancellationToken;
        var executor = await CreateExecutorAsync(
            attribute,
            "[ID<Project>] public static GetProjectNumbers GetProjectIds() => new();",
            "[ID<Project>] public static FindProjectNumber GetProjectId(string name) => new(name);",
            "public static CountNumbers GetIdCount([ID<Project>] int[] ids) => new(ids);",
            "public static GetProjectById GetProject([ID<Project>] int id) => new(id);");

        // act
        var idResult = await executor.ExecuteAsync(
            """{ projectIds launch: projectId(name: "Launch") other: projectId(name: "Other") }""",
            cancellationToken);
        var valueResult = await executor.ExecuteAsync(
            """{ idCount(ids: ["UHJvamVjdDox", "UHJvamVjdDoy"]) project(id: "UHJvamVjdDox") { name } }""",
            cancellationToken);

        // assert
        executor.Schema.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query {
              projectIds: [ID!]!
              projectId(name: String!): ID
              idCount(ids: [ID!]!): Int!
              project(id: ID!): Project!
            }

            type Project {
              id: Int!
              name: String!
            }
            """);
        idResult.MatchInlineSnapshot(
            """
            {
              "data": {
                "projectIds": [
                  "UHJvamVjdDox",
                  "UHJvamVjdDoy"
                ],
                "launch": "UHJvamVjdDox",
                "other": null
              }
            }
            """);
        valueResult.MatchInlineSnapshot(
            """
            {
              "data": {
                "idCount": 2,
                "project": {
                  "name": "Launch"
                }
              }
            }
            """);
    }

    [Theory]
    [InlineData("[QueryType]")]
    [InlineData("[Query]")]
    public async Task Execute_Should_KeepTypeOfAttribute_When_AttributeSetsType(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            attribute,
            "[Text] public static GetProjectNumber GetProjectText() => new(1);");

        // act
        var result = await executor.ExecuteAsync("{ projectText }", TestContext.Current.CancellationToken);

        // assert
        executor.Schema.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query {
              projectText: String
            }
            """);
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "projectText": "1"
              }
            }
            """);
    }

    [Theory]
    [InlineData("[QueryType]", "StreamNumbers")]
    [InlineData("[Query]", "StreamNumbers")]
    [InlineData("[QueryType]", "QueryNumbers")]
    [InlineData("[Query]", "QueryNumbers")]
    [InlineData("[QueryType]", "SelectNumbers")]
    [InlineData("[Query]", "SelectNumbers")]
    public async Task Execute_Should_ReadList_When_ValueIsStreamOrQuery(string attribute, string step)
    {
        // arrange
        var executor = await CreateExecutorAsync(attribute, $"public static {step} GetNumbers() => new();");

        // act
        var result = await executor.ExecuteAsync("{ numbers }", TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "numbers": [
                  1,
                  2
                ]
              }
            }
            """);
    }

    [Theory]
    [InlineData("[QueryType]")]
    [InlineData("[Query]")]
    public async Task Execute_Should_PageValue_When_ValueIsQueryAndResolverHasPaging(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            attribute,
            "[UsePaging] public static QueryProjects GetAllProjects() => new();");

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

    // Hot Chocolate builds one field for the overloads of a [Query] method, from the first of them.
    [Fact]
    public async Task Execute_Should_LeaveFieldAlone_When_FirstOverloadReturnsNoStep()
    {
        // arrange
        var executor = await CreateExecutorAsync(
            "[Query]",
            """[DescribeResultType] public static string GetProject(string name) => $"{name}!";""",
            "[DescribeResultType] public static GetProjectById GetProject(int id) => new(id);");

        // act
        var result = await executor.ExecuteAsync(
            """{ project(name: "Launch") }""",
            TestContext.Current.CancellationToken);

        // assert
        executor.Schema.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query {
              "String"
              project(name: String!): String!
            }
            """);
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "project": "Launch!"
              }
            }
            """);
    }

    [Fact]
    public async Task Execute_Should_RunStep_When_FirstOverloadReturnsStep()
    {
        // arrange
        var executor = await CreateExecutorAsync(
            "[Query]",
            "[DescribeResultType] public static GetProjectById GetProject(int id) => new(id);",
            """[DescribeResultType] public static string GetProject(string name) => $"{name}!";""");

        // act
        var result = await executor.ExecuteAsync("{ project(id: 1) { name } }", TestContext.Current.CancellationToken);

        // assert
        executor.Schema.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query {
              "Project"
              project(id: Int!): Project!
            }

            type Project {
              id: Int!
              name: String!
            }
            """);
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

    // The names end with 0 because the projection does not select the id.
    [Theory]
    [InlineData("[QueryType]")]
    [InlineData("[Query]")]
    public async Task Execute_Should_UseValue_When_ResolverHasProjectionFilteringAndSorting(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            attribute,
            static services => services.AddGraphQL().AddProjections().AddFiltering().AddSorting(),
            """
            [AddIdToName(Order = 0)]
            [UseProjection]
            [UseFiltering]
            [UseSorting]
            public static GetProjectRows GetRows() => new();
            """);

        // act
        var result = await executor.ExecuteAsync(
            """{ rows(where: { name: { neq: "Plan" } }, order: [{ name: ASC }]) { name } }""",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "rows": [
                  {
                    "name": "Archive 0"
                  },
                  {
                    "name": "Launch 0"
                  }
                ]
              }
            }
            """);
    }

    [Theory]
    [InlineData("[QueryType]")]
    [InlineData("[Query]")]
    public async Task Execute_Should_InferTypeFromValue_When_ResolverHasAttributes(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            attribute,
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
        var code = GeneratedCode.Create(Steps, FailingSteps, Attributes, CreateQueries(attribute, resolvers));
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
            using HotChocolate.Data;
            using HotChocolate.Types;
            using HotChocolate.Types.Relay;

            namespace Board;

            """;
        return attribute is "[QueryType]"
            ? $"{usings}[QueryType] public static partial class Queries {{ {string.Join('\n', resolvers)} }}"
            : $"{usings}public static class Queries {{ [Query] {string.Join("\n[Query] ", resolvers)} }}";
    }
}
