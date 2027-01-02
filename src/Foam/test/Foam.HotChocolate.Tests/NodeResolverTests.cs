using System.Text;
using CookieCrumble;
using HotChocolate;
using HotChocolate.Execution;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.HotChocolate.Tests;

/// <summary>
/// Tests that a node resolver that returns a step answers like one that returns the value or the error itself, as a
/// member of an <c>[ObjectType&lt;T&gt;]</c> class and of a <c>[QueryType]</c> class.
/// </summary>
public sealed class NodeResolverTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    // The projects 1 and 2 exist, project 5 is null and project 9 throws. An even id waits first.
    private const string Projects =
        """
        using System;
        using System.Reflection;
        using System.Threading;
        using System.Threading.Tasks;
        using Foam;
        using HotChocolate;
        using HotChocolate.Types;
        using HotChocolate.Types.Descriptors;
        using HotChocolate.Types.Relay;
        using static Foam.Flow;

        namespace Board;

        public sealed record Project(int Id, string Name);

        public sealed record Shelf(int Id);

        public sealed record ProjectNotFound(int Id);

        [Step]
        public readonly partial record struct GetProjectById(int Id)
        {
            private async Task<Result<Project?>> Execute(CancellationToken cancellationToken)
            {
                if (Id % 2 is 0)
                {
                    await Task.Delay(1, cancellationToken);
                }
                return Id switch
                {
                    1 or 2 => Ok<Project?>(new Project(Id, $"Project {Id}")),
                    5 => Ok<Project?>(null),
                    9 => throw new InvalidOperationException("secret"),
                    _ => Error(new ProjectNotFound(Id))
                };
            }
        }

        [Step]
        public readonly partial record struct GetShelfById(int Id)
        {
            private Result<Shelf> Execute() => Id is 1 ? Ok(new Shelf(Id)) : Error("secret");
        }

        public sealed class StoreException(string message) : Exception(message);

        [Step]
        public readonly partial record struct FailWithText(int Id)
        {
            private Result<Project> Execute() => Error("secret");
        }

        [Step]
        public readonly partial record struct FailWithException(int Id)
        {
            private Result<Project> Execute() => Error(new StoreException("secret"));
        }

        [Step]
        public sealed partial record RunChild(IStep<Project?> Child)
        {
            private IStep<Project?> Execute() => Child;
        }

        [Step]
        public readonly partial record struct WaitForProject(int Id)
        {
            private async Task<Project> Execute(
                TaskCompletionSource<CancellationToken> started,
                CancellationToken cancellationToken)
            {
                started.SetResult(cancellationToken);
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return new(Id, "");
            }
        }

        public static class Ordinary
        {
            public static async Task<object?> FindProjectAsync(int id)
            {
                if (id % 2 is 0)
                {
                    await Task.Delay(1);
                }
                return id switch
                {
                    1 or 2 => new Project(id, $"Project {id}"),
                    5 => null,
                    9 => throw new InvalidOperationException("secret"),
                    _ => ErrorBuilder.New().SetMessage("Project not found.").SetCode("ProjectNotFound").Build()
                };
            }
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

    private const string StepResolver = "public static GetProjectById GetProject(int id) => new(id);";

    private const string OrdinaryResolver =
        "[GraphQLType<ObjectType<Project>>] public static Task<object?> GetProject(int id)"
            + " => Ordinary.FindProjectAsync(id);";

    private const string Fragment = "fragment P on Project { name }";

    [Theory]
    [InlineData("[ObjectType<Project>]")]
    [InlineData("[QueryType]")]
    public async Task BuildSchema_Should_EqualSchemaOfOrdinaryResolver_When_NodeResolverReturnsStep(string attribute)
    {
        // act
        var step = await CreateExecutorAsync(attribute, StepResolver);
        var ordinary = await CreateExecutorAsync(
            attribute,
            "public static Project? GetProject(int id) => new(id, \"\");");

        // assert
        Assert.Equal(ordinary.Schema.ToString(), step.Schema.ToString());
        Assert.Contains("type Project implements Node {", step.Schema.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[ObjectType<Project>]")]
    [InlineData("[QueryType]")]
    public async Task Execute_Should_ReturnObjects_When_NodesExist(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(attribute, StepResolver);

        // act
        var result = await executor.ExecuteAsync(
            $"{{ node(id: {Id(1)}) {{ id ...P }} nodes(ids: [{Id(2)}, {Id(1)}]) {{ ...P }} }} {Fragment}",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "node": {
                  "id": "UHJvamVjdDox",
                  "name": "Project 1"
                },
                "nodes": [
                  {
                    "name": "Project 2"
                  },
                  {
                    "name": "Project 1"
                  }
                ]
              }
            }
            """);
    }

    // Project 3 fails at once and project 4 waits before it fails.
    [Theory]
    [InlineData("[ObjectType<Project>]")]
    [InlineData("[QueryType]")]
    public async Task Execute_Should_ReturnErrorWithIndex_When_SomeNodesFail(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(attribute, StepResolver);

        // act
        var result = await executor.ExecuteAsync(
            $"{{ nodes(ids: [{Id(2)}, {Id(4)}, {Id(3)}, {Id(5)}, {Id(1)}]) {{ ...P }} }} {Fragment}",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Project not found.",
                  "path": [
                    "nodes",
                    1
                  ],
                  "extensions": {
                    "code": "ProjectNotFound"
                  }
                },
                {
                  "message": "Project not found.",
                  "path": [
                    "nodes",
                    2
                  ],
                  "extensions": {
                    "code": "ProjectNotFound"
                  }
                }
              ],
              "data": {
                "nodes": [
                  {
                    "name": "Project 2"
                  },
                  null,
                  null,
                  null,
                  {
                    "name": "Project 1"
                  }
                ]
              }
            }
            """);
    }

    [Theory]
    [InlineData("[ObjectType<Project>]", 3)]
    [InlineData("[ObjectType<Project>]", 4)]
    [InlineData("[QueryType]", 3)]
    [InlineData("[QueryType]", 4)]
    public async Task Execute_Should_ReturnError_When_NodeFails(string attribute, int id)
    {
        // arrange
        var executor = await CreateExecutorAsync(attribute, StepResolver);

        // act
        var result = await executor.ExecuteAsync(
            $"{{ node(id: {Id(id)}) {{ id }} }}",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Project not found.",
                  "path": [
                    "node"
                  ],
                  "extensions": {
                    "code": "ProjectNotFound"
                  }
                }
              ],
              "data": {
                "node": null
              }
            }
            """);
    }

    [Theory]
    [InlineData("{ node(id: P1) { id ...P } }")]
    [InlineData("{ node(id: P3) { id } }")]
    [InlineData("{ node(id: P4) { id } }")]
    [InlineData("{ node(id: P5) { id } }")]
    [InlineData("{ node(id: P9) { id } }")]
    [InlineData("{ a: node(id: P3) { id } b: node(id: P1) { id } c: node(id: P4) { id } }")]
    [InlineData("{ nodes(ids: [P1, P3, P9, P2, P4, P5, P1]) { id ...P } }")]
    [InlineData("{ nodes(ids: P1) { id } }")]
    [InlineData("{ nodes(ids: P3) { id } }")]
    [InlineData("{ nodes(ids: [P3, OTHER, P1]) { id } }")]
    [InlineData("{ node(id: OTHER) { id } }")]
    [InlineData("{ nodes(ids: []) { id } }")]
    public async Task Execute_Should_AnswerLikeOrdinaryResolver_When_NodeResolverReturnsStep(string query)
    {
        // arrange
        var request = query
            .Replace("OTHER", Id(1, "Shelf"), StringComparison.Ordinal)
            .Replace("P1", Id(1), StringComparison.Ordinal)
            .Replace("P2", Id(2), StringComparison.Ordinal)
            .Replace("P3", Id(3), StringComparison.Ordinal)
            .Replace("P4", Id(4), StringComparison.Ordinal)
            .Replace("P5", Id(5), StringComparison.Ordinal)
            .Replace("P9", Id(9), StringComparison.Ordinal);
        if (query.Contains("...P", StringComparison.Ordinal))
        {
            request += Fragment;
        }

        foreach (var attribute in new[] { "[ObjectType<Project>]", "[QueryType]" })
        {
            var step = await CreateExecutorAsync(attribute, StepResolver);
            var ordinary = await CreateExecutorAsync(attribute, OrdinaryResolver);

            // act
            var actual = await step.ExecuteAsync(request, TestContext.Current.CancellationToken);
            var expected = await ordinary.ExecuteAsync(request, TestContext.Current.CancellationToken);

            // assert
            Assert.Equal(expected.ToJson(), actual.ToJson());
            Assert.DoesNotContain("secret", actual.ToJson(), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("[ObjectType<Project>]")]
    [InlineData("[QueryType]")]
    public async Task Execute_Should_SendFixedMessage_When_NodeStepDoesNotDeclareError(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            attribute,
            "public static RunChild GetProject(int id) => new(new GetProjectById(id));");

        // act
        var result = await executor.ExecuteAsync(
            $"{{ nodes(ids: [{Id(1)}, {Id(3)}]) {{ id }} }}",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The step failed.",
                  "path": [
                    "nodes",
                    1
                  ],
                  "extensions": {
                    "code": "ProjectNotFound"
                  }
                }
              ],
              "data": {
                "nodes": [
                  {
                    "id": "UHJvamVjdDox"
                  },
                  null
                ]
              }
            }
            """);
    }

    [Theory]
    [InlineData("[ObjectType<Project>]", "FailWithText", "String", "The step failed.")]
    [InlineData("[ObjectType<Project>]", "FailWithException", "StoreException", "Store exception.")]
    [InlineData("[QueryType]", "FailWithText", "String", "The step failed.")]
    [InlineData("[QueryType]", "FailWithException", "StoreException", "Store exception.")]
    public async Task Execute_Should_NotSendValueOfError_When_NodeStepFailsWithTextOrException(
        string attribute,
        string step,
        string code,
        string message)
    {
        // arrange
        var executor = await CreateExecutorAsync(attribute, $"public static {step} GetProject(int id) => new(id);");

        // act
        var result = await executor.ExecuteAsync(
            $"{{ nodes(ids: [{Id(1)}]) {{ id }} }}",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            $$"""
            {
              "errors": [
                {
                  "message": "{{message}}",
                  "path": [
                    "nodes",
                    0
                  ],
                  "extensions": {
                    "code": "{{code}}"
                  }
                }
              ],
              "data": {
                "nodes": [
                  null
                ]
              }
            }
            """);
    }

    [Theory]
    [InlineData("[ObjectType<Project>]")]
    [InlineData("[QueryType]")]
    public async Task Execute_Should_PassValueToMiddleware_When_AttributeOfNodeResolverAddsMiddleware(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(attribute, "[AddResultType] " + StepResolver);

        // act
        var result = await executor.ExecuteAsync(
            $"{{ node(id: {Id(1)}) {{ ...P }} }} {Fragment}",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "node": {
                  "name": "Project 1 Project"
                }
              }
            }
            """);
    }

    [Theory]
    [InlineData(
        "[ObjectType<Project>]",
        "Task<GetProjectById> GetProject(int id) => Task.FromResult(new GetProjectById(id))")]
    [InlineData("[ObjectType<Project>]", "ValueTask<GetProjectById> GetProject(int id) => new(new GetProjectById(id))")]
    [InlineData("[QueryType]", "Task<GetProjectById> GetProject(int id) => Task.FromResult(new GetProjectById(id))")]
    [InlineData("[QueryType]", "ValueTask<GetProjectById> GetProject(int id) => new(new GetProjectById(id))")]
    public async Task Execute_Should_RunStep_When_NodeResolverReturnsTaskOfStep(string attribute, string resolver)
    {
        // arrange
        var executor = await CreateExecutorAsync(attribute, $"public static {resolver};");

        // act
        var result = await executor.ExecuteAsync(
            $"{{ nodes(ids: [{Id(1)}, {Id(4)}]) {{ id }} }}",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Project not found.",
                  "path": [
                    "nodes",
                    1
                  ],
                  "extensions": {
                    "code": "ProjectNotFound"
                  }
                }
              ],
              "data": {
                "nodes": [
                  {
                    "id": "UHJvamVjdDox"
                  },
                  null
                ]
              }
            }
            """);
    }

    // The two types have a step, or one of them has an ordinary resolver.
    [Theory]
    [InlineData("public static GetShelfById GetShelf(int id) => new(id);")]
    [InlineData("public static Shelf GetShelf(int id) => new(id);")]
    public async Task Execute_Should_UseResolverOfType_When_SchemaHasTwoNodeTypes(string shelfResolver)
    {
        // arrange
        var executor = await CreateExecutorWithTypesAsync(
            CreateType("[ObjectType<Project>]", "ProjectNode", $"[NodeResolver] {StepResolver}"),
            CreateType("[ObjectType<Shelf>]", "ShelfNode", $"[NodeResolver] {shelfResolver}"),
            CreateType("[QueryType]", "Queries", "public static int GetOne() => 1;"));

        // act
        var result = await executor.ExecuteAsync(
            $"{{ nodes(ids: [{Id(1, "Shelf")}, {Id(1)}, {Id(3)}]) {{ __typename id }} }}",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Project not found.",
                  "path": [
                    "nodes",
                    2
                  ],
                  "extensions": {
                    "code": "ProjectNotFound"
                  }
                }
              ],
              "data": {
                "nodes": [
                  {
                    "__typename": "Shelf",
                    "id": "U2hlbGY6MQ=="
                  },
                  {
                    "__typename": "Project",
                    "id": "UHJvamVjdDox"
                  },
                  null
                ]
              }
            }
            """);
    }

    // The resolver of the query field is the node resolver, or both return the same step.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Execute_Should_ReturnErrorOfEachField_When_TypeIsQueryFieldAndNode(bool isOneResolver)
    {
        // arrange
        var executor = isOneResolver
            ? await CreateExecutorAsync("[QueryType]", StepResolver)
            : await CreateExecutorWithTypesAsync(
                CreateType("[ObjectType<Project>]", "ProjectNode", $"[NodeResolver] {StepResolver}"),
                CreateType(
                    "[QueryType]",
                    "Queries",
                    "public static GetProjectById GetProject([ID<Project>] int id) => new(id);"));

        // act
        var found = await executor.ExecuteAsync(
            $"{{ project(id: {Id(1)}) {{ name }} node(id: {Id(1)}) {{ id }} }}",
            TestContext.Current.CancellationToken);
        var failed = await executor.ExecuteAsync(
            $"{{ project(id: {Id(3)}) {{ name }} }}",
            TestContext.Current.CancellationToken);

        // assert
        found.MatchInlineSnapshot(
            """
            {
              "data": {
                "project": {
                  "name": "Project 1"
                },
                "node": {
                  "id": "UHJvamVjdDox"
                }
              }
            }
            """);
        failed.MatchInlineSnapshot(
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

    [Theory]
    [InlineData("[ObjectType<Project>]")]
    [InlineData("[QueryType]")]
    public async Task Execute_Should_CancelNodeStep_When_RequestIsCanceled(string attribute)
    {
        // arrange
        using var request = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var started = new TaskCompletionSource<CancellationToken>();
        var executor = await TestSchema.CreateExecutorAsync(
            builder => builder.AddGlobalObjectIdentification().Services.AddSingleton(started),
            Projects,
            CreateType(
                attribute,
                "Resolvers",
                "[NodeResolver] public static WaitForProject GetProject(int id) => new(id);"),
            CreateType("[QueryType]", "Queries", "public static int GetOne() => 1;"));

        // act
        var execution = executor.ExecuteAsync($"{{ nodes(ids: [{Id(1)}]) {{ id }} }}", request.Token);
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

    // Hot Chocolate declares the method that completes the node resolver only for the last one of a class.
    [Theory]
    [InlineData("[NodeResolver] public static GetProjectById GetProject(int id) => new(id);")]
    [InlineData("[NodeResolver] public static Project GetProject(int id) => new(id, \"Project 1\");")]
    public async Task Execute_Should_UseLastNodeResolver_When_ClassHasSeveral(string last)
    {
        // arrange
        var executor = await CreateExecutorWithTypesAsync(
            CreateType(
                "[ObjectType<Project>]",
                "ProjectNode",
                $"[NodeResolver] public static GetProjectById GetOther(int id) => new(3);\n{last}"),
            CreateType("[QueryType]", "Queries", "public static int GetOne() => 1;"));

        // act
        var result = await executor.ExecuteAsync(
            $"{{ node(id: {Id(1)}) {{ ...P }} }} {Fragment}",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "node": {
                  "name": "Project 1"
                }
              }
            }
            """);
    }

    private static string Id(int id, string type = "Project")
        => $"\"{Convert.ToBase64String(Encoding.UTF8.GetBytes($"{type}:{id}"))}\"";

    private static string CreateType(string attribute, string name, string members)
        => $$"""
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Relay;

            namespace Board;

            {{attribute}}
            public static partial class {{name}}
            {
                {{members}}
            }
            """;

    private static Task<IRequestExecutor> CreateExecutorAsync(string attribute, string resolver)
        => CreateExecutorWithTypesAsync(
            CreateType(attribute, "Resolvers", $"[NodeResolver] {resolver}"),
            CreateType("[QueryType]", "Queries", "public static int GetOne() => 1;"));

    private static Task<IRequestExecutor> CreateExecutorWithTypesAsync(params string[] types)
        => TestSchema.CreateExecutorAsync(
            static builder => builder.AddGlobalObjectIdentification(),
            [Projects, .. types]);
}
