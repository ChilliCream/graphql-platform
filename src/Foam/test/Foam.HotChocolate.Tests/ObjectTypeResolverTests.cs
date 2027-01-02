using CookieCrumble;
using HotChocolate;
using HotChocolate.Execution;

namespace Foam.HotChocolate.Tests;

/// <summary>
/// Tests the fields of an <c>[ObjectType&lt;T&gt;]</c> class whose resolver returns a step.
/// </summary>
public sealed class ObjectTypeResolverTests
{
    private const string Projects =
        """
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Foam;
        using HotChocolate;
        using HotChocolate.Types;
        using static Foam.Flow;

        namespace Board;

        public sealed record Project(int Id, string Name);

        public sealed record User(string Name);

        public sealed record OwnerNotFound(int ProjectId, string Message);

        // Project 2 has no owner.
        [Step]
        public readonly partial record struct GetOwner(int ProjectId)
        {
            private async Task<Result<User>> Execute()
            {
                await Task.Yield();
                return ProjectId is 2
                    ? Error(new OwnerNotFound(ProjectId, $"Project {ProjectId} has no owner."))
                    : Ok(new User($"Owner {ProjectId}"));
            }
        }

        [Step]
        public readonly partial record struct FindOwner(int ProjectId)
        {
            private Result<User?> Execute()
                => ProjectId is 2
                    ? Error(new OwnerNotFound(ProjectId, $"Project {ProjectId} has no owner."))
                    : Ok<User?>(new User($"Owner {ProjectId}"));
        }

        [Step]
        public readonly partial record struct GetTaskNames(int ProjectId, string Prefix)
        {
            private List<string> Execute() => [$"{Prefix} {ProjectId}.1", $"{Prefix} {ProjectId}.2"];
        }

        [QueryType]
        public static partial class Queries
        {
            public static Project[] GetProjects() => [new(1, "Launch"), new(2, "Archive"), new(3, "Plan")];

            public static Project?[] GetOptionalProjects() => [new(1, "Launch"), new(2, "Archive"), new(3, "Plan")];
        }
        """;

    private const string StepFields =
        """
        using HotChocolate;
        using HotChocolate.Types;

        namespace Board;

        [ObjectType<Project>]
        public static partial class ProjectNode
        {
            public static GetOwner GetOwner([Parent] Project project) => new(project.Id);

            public static FindOwner GetOptionalOwner([Parent] Project project) => new(project.Id);

            public static GetTaskNames GetTaskNames([Parent] Project project, string prefix = "Task")
                => new(project.Id, prefix);
        }
        """;

    private const string OrdinaryFields =
        """
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using HotChocolate;
        using HotChocolate.Types;

        namespace Board;

        [ObjectType<Project>]
        public static partial class ProjectNode
        {
            [GraphQLType<NonNullType<ObjectType<User>>>]
            public static async Task<object> GetOwner([Parent] Project project)
            {
                await Task.Yield();
                return Find(project.Id);
            }

            [GraphQLType<ObjectType<User>>]
            public static Task<object> GetOptionalOwner([Parent] Project project)
                => Task.FromResult(Find(project.Id));

            public static List<string> GetTaskNames([Parent] Project project, string prefix = "Task")
                => [$"{prefix} {project.Id}.1", $"{prefix} {project.Id}.2"];

            private static object Find(int id)
                => id is 2
                    ? ErrorBuilder.New().SetMessage("Project 2 has no owner.").SetCode("OwnerNotFound").Build()
                    : new User($"Owner {id}");
        }
        """;

    [Fact]
    public async Task BuildSchema_Should_ShowValuesOfSteps_When_FieldsReturnSteps()
    {
        // act
        var step = await TestSchema.CreateExecutorAsync(Projects, StepFields);
        var ordinary = await TestSchema.CreateExecutorAsync(Projects, OrdinaryFields);

        // assert
        Assert.Equal(ordinary.Schema.ToString(), step.Schema.ToString());
        Assert.Contains(
            """
            type Project {
              owner: User!
              optionalOwner: User
              taskNames(prefix: String! = "Task"): [String!]!
              id: Int!
              name: String!
            }
            """,
            step.Schema.ToString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Execute_Should_RunSteps_When_FieldsHaveParentAndArgument()
    {
        // arrange
        var executor = await TestSchema.CreateExecutorAsync(Projects, StepFields);

        // act
        var result = await executor.ExecuteAsync(
            """{ projects { optionalOwner { name } taskNames other: taskNames(prefix: "Item") } }""",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Project 2 has no owner.",
                  "path": [
                    "projects",
                    1,
                    "optionalOwner"
                  ],
                  "extensions": {
                    "code": "OwnerNotFound"
                  }
                }
              ],
              "data": {
                "projects": [
                  {
                    "optionalOwner": {
                      "name": "Owner 1"
                    },
                    "taskNames": [
                      "Task 1.1",
                      "Task 1.2"
                    ],
                    "other": [
                      "Item 1.1",
                      "Item 1.2"
                    ]
                  },
                  {
                    "optionalOwner": null,
                    "taskNames": [
                      "Task 2.1",
                      "Task 2.2"
                    ],
                    "other": [
                      "Item 2.1",
                      "Item 2.2"
                    ]
                  },
                  {
                    "optionalOwner": {
                      "name": "Owner 3"
                    },
                    "taskNames": [
                      "Task 3.1",
                      "Task 3.2"
                    ],
                    "other": [
                      "Item 3.1",
                      "Item 3.2"
                    ]
                  }
                ]
              }
            }
            """);
    }

    // The null goes up to the first nullable field: the item of the list, or the response.
    [Theory]
    [InlineData("optionalProjects")]
    [InlineData("projects")]
    public async Task Execute_Should_AnswerLikeOrdinaryResolver_When_NonNullFieldFails(string field)
    {
        // arrange
        var step = await TestSchema.CreateExecutorAsync(Projects, StepFields);
        var ordinary = await TestSchema.CreateExecutorAsync(Projects, OrdinaryFields);
        var query = $"{{ {field} {{ owner {{ name }} }} }}";

        // act
        var result = await step.ExecuteAsync(query, TestContext.Current.CancellationToken);
        var expected = await ordinary.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expected.ToJson(), result.ToJson());
        Assert.Contains("\"code\": \"OwnerNotFound\"", result.ToJson(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Execute_Should_NullOnlyItem_When_NonNullFieldFailsBelowNullableItem()
    {
        // arrange
        var executor = await TestSchema.CreateExecutorAsync(Projects, StepFields);

        // act
        var result = await executor.ExecuteAsync(
            "{ optionalProjects { owner { name } } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Project 2 has no owner.",
                  "path": [
                    "optionalProjects",
                    1,
                    "owner"
                  ],
                  "extensions": {
                    "code": "OwnerNotFound"
                  }
                }
              ],
              "data": {
                "optionalProjects": [
                  {
                    "owner": {
                      "name": "Owner 1"
                    }
                  },
                  null,
                  {
                    "owner": {
                      "name": "Owner 3"
                    }
                  }
                ]
              }
            }
            """);
    }
}
