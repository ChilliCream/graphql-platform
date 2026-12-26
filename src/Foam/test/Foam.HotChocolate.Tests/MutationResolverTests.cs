using CookieCrumble;
using HotChocolate;
using HotChocolate.Execution;
using HotChocolate.Execution.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.HotChocolate.Tests;

/// <summary>
/// Tests that the declared errors of a step are the errors of the mutation payload, for members of a
/// <c>[MutationType]</c> class and for <c>[Mutation]</c> methods.
/// </summary>
public sealed partial class MutationResolverTests
{
    // Two fields that share an error, one with six errors and one without errors.
    private static readonly string[] s_projectMutations =
    [
        """[GraphQLName("renameProject")] public static RenameProject Rename(int id, string name) => new(id, name);""",
        """[GraphQLName("archiveProject")] public static ArchiveProject Archive(int id) => new(id);""",
        """[GraphQLName("checkProject")] public static CheckProject Check(int id) => new(id);""",
        """[GraphQLName("countProjects")] public static CountProjects Count() => new();"""
    ];

    [Theory]
    [InlineData("[MutationType]")]
    [InlineData("[Mutation]")]
    public async Task BuildSchema_Should_ListDeclaredErrors_When_MutationConventionsAreAdded(string attribute)
    {
        // act
        var executor = await CreateExecutorAsync(attribute, s_projectMutations);

        // assert
        executor.Schema.MatchInlineSnapshot(
            """
            schema {
              query: Query
              mutation: Mutation
            }

            type Query {
              version: Int!
            }

            type Mutation {
              renameProject(input: RenameProjectInput!): RenameProjectPayload!
              archiveProject(input: ArchiveProjectInput!): ArchiveProjectPayload!
              checkProject(input: CheckProjectInput!): CheckProjectPayload!
              countProjects: CountProjectsPayload!
            }

            type AccessDenied implements Error {
              message: String!
              id: Int!
            }

            type ArchiveProjectPayload {
              project: Project
              errors: [ArchiveProjectError!]
            }

            type CheckProjectPayload {
              project: Project
              errors: [CheckProjectError!]
            }

            type CountProjectsPayload {
              int: Int
            }

            type Project {
              id: Int!
              name: String!
            }

            type ProjectClosed implements Error {
              message: String!
              id: Int!
            }

            type ProjectFrozen implements Error {
              message: String!
              id: Int!
            }

            type ProjectLocked implements Error {
              message: String!
            }

            type ProjectNotFound implements Error {
              message: String!
              id: Int!
            }

            type ProjectStale implements Error {
              message: String!
              id: Int!
            }

            type QuotaExceeded implements Error {
              limit: Int!
              message: String!
            }

            type RenameProjectPayload {
              project: Project
              errors: [RenameProjectError!]
            }

            interface Error {
              message: String!
            }

            union ArchiveProjectError = ProjectNotFound

            union CheckProjectError =
              | QuotaExceeded
              | AccessDenied
              | ProjectClosed
              | ProjectFrozen
              | ProjectLocked
              | ProjectStale

            union RenameProjectError = AccessDenied | ProjectNotFound

            input ArchiveProjectInput {
              id: Int!
            }

            input CheckProjectInput {
              id: Int!
            }

            input RenameProjectInput {
              id: Int!
              name: String!
            }
            """);
    }

    [Theory]
    [InlineData("[MutationType]")]
    [InlineData("[Mutation]")]
    public async Task Execute_Should_ReturnValue_When_StepSucceeds(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(attribute, s_projectMutations);

        // act
        var result = await executor.ExecuteAsync(
            """
            mutation {
              renameProject(input: { id: 1, name: "Start" }) { project { id name } errors { __typename } }
              countProjects { int }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "renameProject": {
                  "project": {
                    "id": 1,
                    "name": "Start"
                  },
                  "errors": null
                },
                "countProjects": {
                  "int": 2
                }
              }
            }
            """);
    }

    [Theory]
    [InlineData("[MutationType]")]
    [InlineData("[Mutation]")]
    public async Task Execute_Should_ReturnPayloadErrors_When_StepFails(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(attribute, s_projectMutations);

        // act
        var result = await executor.ExecuteAsync(
            """
            mutation {
              missing: renameProject(input: { id: 3, name: "Start" }) {
                project { name }
                errors { __typename ... on Error { message } ... on ProjectNotFound { id } }
              }
              denied: renameProject(input: { id: 1, name: "" }) {
                errors { __typename ... on Error { message } }
              }
              archived: archiveProject(input: { id: 3 }) {
                errors { ... on ProjectNotFound { id message } }
              }
              next: countProjects { int }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "missing": {
                  "project": null,
                  "errors": [
                    {
                      "__typename": "ProjectNotFound",
                      "message": "Project not found.",
                      "id": 3
                    }
                  ]
                },
                "denied": {
                  "errors": [
                    {
                      "__typename": "AccessDenied",
                      "message": "Access denied."
                    }
                  ]
                },
                "archived": {
                  "errors": [
                    {
                      "id": 3,
                      "message": "Project not found."
                    }
                  ]
                },
                "next": {
                  "int": 2
                }
              }
            }
            """);
    }

    [Theory]
    [InlineData("LockWithMessage", "ProjectLocked", "Ada locked the project.")]
    [InlineData("LockWithNullMessage", "ProjectLocked", "Project locked.")]
    [InlineData("LockWithBlankMessage", "ProjectLocked", "Project locked.")]
    // The base error comes first in the contract and must not hide the derived one.
    [InlineData("FindMissingShelf", "ShelfMissing", "Shelf missing.")]
    [InlineData("FindShelfError", "AnyShelfError", "Any shelf error.")]
    // The step does not declare the derived type of this error.
    [InlineData("FindHiddenShelfError", "AnyShelfError", "Any shelf error.")]
    [InlineData("CheckForms", "ValidationFailed", "Validation failed.")]
    [InlineData("FailWithInterface", "INameConflict", "The name is taken.")]
    [InlineData("FailWithGenericError", "MissingOfString", "Missing.")]
    [InlineData("FailWithIgnoredMessage", "MessageIsIgnored", "Message is ignored.")]
    public async Task Execute_Should_ReturnTypeAndMessage_When_ErrorIsInPayload(
        string step,
        string type,
        string message)
    {
        // arrange
        var executor = await CreateExecutorAsync("[MutationType]", $"public static {step} Change() => new();");

        // act
        var result = await executor.ExecuteAsync(
            "mutation { change { int errors { __typename ... on Error { message } } } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            $$"""
            {
              "data": {
                "change": {
                  "int": null,
                  "errors": [
                    {
                      "__typename": "{{type}}",
                      "message": "{{message}}"
                    }
                  ]
                }
              }
            }
            """);
    }

    // Each of these errors has a property or a method that would send something nobody wrote for a client.
    [Fact]
    public async Task BuildSchema_Should_ListOnlyErrorsWithoutException_When_StepsDeclareErrors()
    {
        // act
        var executor = await CreateExecutorAsync(
            "[MutationType]",
            "public static FailWithException First() => new();",
            "public static CheckForms Second() => new();",
            "public static FailWithCause Third() => new();");

        // assert
        executor.Schema.MatchInlineSnapshot(
            """
            schema {
              query: Query
              mutation: Mutation
            }

            type Query {
              version: Int!
            }

            type Mutation {
              first: FirstPayload!
              second: SecondPayload!
              third: ThirdPayload!
            }

            type FirstPayload {
              int: Int
            }

            type SecondPayload {
              int: Int
              errors: [SecondError!]
            }

            type ThirdPayload {
              int: Int
            }

            type ValidationFailed implements Error {
              message: String!
            }

            interface Error {
              message: String!
            }

            union SecondError = ValidationFailed
            """);
    }

    // The interface offers the stack trace, which a thrown exception would fill.
    [Fact]
    public async Task Execute_Should_ReturnGraphQLError_When_ExceptionImplementsDeclaredInterface()
    {
        // arrange
        var executor = await CreateExecutorAsync(
            "[MutationType]",
            "public static FailWithExceptionAsInterface Change(bool isThrown) => new(isThrown);");
        const string errors = "errors { ... on ITraceable { message stackTrace } }";

        // act
        var result = await executor.ExecuteAsync(
            $"mutation {{ change(input: {{ isThrown: true }}) {{ {errors} }} }}",
            TestContext.Current.CancellationToken);
        var recordResult = await executor.ExecuteAsync(
            $"mutation {{ change(input: {{ isThrown: false }}) {{ {errors} }} }}",
            TestContext.Current.CancellationToken);

        // assert
        MatchGraphQLError(result, "ITraceable", "Traceable.");
        recordResult.MatchInlineSnapshot(
            """
            {
              "data": {
                "change": {
                  "errors": [
                    {
                      "message": "Nothing was thrown.",
                      "stackTrace": null
                    }
                  ]
                }
              }
            }
            """);
    }

    // With a middleware, the fields of the payload do not see the local state of the mutation field.
    [Theory]
    [InlineData("[MutationType]", "FindHiddenShelfError", "AnyShelfError", "Any shelf error.")]
    [InlineData("[Mutation]", "FindHiddenShelfError", "AnyShelfError", "Any shelf error.")]
    [InlineData("[MutationType]", "FailWithInterface", "INameConflict", "The name is taken.")]
    [InlineData("[Mutation]", "FailWithInterface", "INameConflict", "The name is taken.")]
    public async Task Execute_Should_ReturnDeclaredType_When_EveryFieldHasMiddleware(
        string attribute,
        string step,
        string type,
        string message)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            attribute,
            static builder => builder.AddMutationConventions().UseField(static next => context => next(context)),
            $"public static {step} Change() => new();");

        // act
        var result = await executor.ExecuteAsync(
            "mutation { change { errors { __typename ... on Error { message } } } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            $$"""
            {
              "data": {
                "change": {
                  "errors": [
                    {
                      "__typename": "{{type}}",
                      "message": "{{message}}"
                    }
                  ]
                }
              }
            }
            """);
    }

    [Theory]
    [InlineData("[MutationType]")]
    [InlineData("[Mutation]")]
    public async Task Execute_Should_MatchOrdinaryResolver_When_BothDeclareSameErrors(string attribute)
    {
        // arrange
        const string request =
            """
            mutation {
              ok: reserve(input: { id: 1 }) { int errors { __typename } }
              full: reserve(input: { id: 2 }) { int errors { ... on QuotaExceeded { limit message } } }
              taken: reserve(input: { id: 3 }) { int errors { ... on SeatTaken { seat message } } }
            }
            """;
        var executor = await CreateExecutorAsync(
            attribute,
            """[GraphQLName("reserve")] public static ReserveSeat Reserve(int id) => new(id);""");
        var ordinaryExecutor = await CreateExecutorAsync(
            attribute,
            """
            [GraphQLName("reserve")]
            public static FieldResult<int, QuotaExceeded, SeatTaken> Reserve(int id)
                => id switch
                {
                    1 => new(1),
                    2 => new(new QuotaExceeded(5, "The limit is 5.")),
                    _ => new(new SeatTaken(id, "The seat is taken."))
                };
            """);

        // act
        var result = await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);
        var ordinaryResult = await ordinaryExecutor.ExecuteAsync(request, TestContext.Current.CancellationToken);

        // assert
        var schema = executor.Schema.ToString();
        Assert.Contains("union ReserveError = QuotaExceeded | SeatTaken", schema, StringComparison.Ordinal);
        Assert.Contains("\"The seat is taken.\"", result.ToJson(), StringComparison.Ordinal);
        Assert.Equal(ordinaryExecutor.Schema.ToString(), schema);
        Assert.Equal(ordinaryResult.ToJson(), result.ToJson());
    }

    // The ordinary resolvers come first, so that Hot Chocolate finds the error types there.
    [Theory]
    [InlineData("[MutationType]")]
    [InlineData("[Mutation]")]
    public async Task Execute_Should_ReturnPayloadErrors_When_OrdinaryResolverNamesSameErrors(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            attribute,
            "[Error<ProjectNotFound>] public static FieldResult<int> First() => new(new ProjectNotFound(4));",
            """
            [Error<AnyShelfError>]
            [Error<ShelfMissing>]
            public static FieldResult<int> Second() => new(new ShelfMissing(2, "Attic"));
            """,
            "public static GetProjectNumber Third(int id) => new(id);",
            "public static FindMissingShelf Fourth() => new();");

        // act
        var result = await executor.ExecuteAsync(
            """
            mutation {
              first { errors { ... on ProjectNotFound { id message } } }
              second { errors { __typename ... on Error { message } } }
              third(input: { id: 3 }) { errors { ... on ProjectNotFound { id message } } }
              fourth { errors { __typename ... on Error { message } } }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "first": {
                  "errors": [
                    {
                      "id": 4,
                      "message": "Project not found."
                    }
                  ]
                },
                "second": {
                  "errors": [
                    {
                      "__typename": "ShelfMissing",
                      "message": "Shelf missing."
                    }
                  ]
                },
                "third": {
                  "errors": [
                    {
                      "id": 3,
                      "message": "Project not found."
                    }
                  ]
                },
                "fourth": {
                  "errors": [
                    {
                      "__typename": "ShelfMissing",
                      "message": "Shelf missing."
                    }
                  ]
                }
              }
            }
            """);
    }

    [Theory]
    [InlineData("FailWithText", "String", "The step failed.")]
    [InlineData("FailWithNumber", "Int64", "The step failed.")]
    [InlineData("FailWithArray", "String[]", "The step failed.")]
    [InlineData("FailWithTuple", "ValueTuple", "The step failed.")]
    [InlineData("FailWithEnum", "StoreProblem", "Store problem.")]
    [InlineData("FailWithCollection", "ProblemList", "Problem list.")]
    [InlineData("FailWithDelegate", "ReadProblem", "Read problem.")]
    [InlineData("FailWithSystemType", "Uri", "Uri.")]
    [InlineData("FailWithAnyException", "Exception", "Exception.")]
    [InlineData("FailWithFactory", "ProblemFactory", "Problem factory.")]
    // The object type would send what is written for a log, or a message that is no text.
    [InlineData("FailWithException", "StoreException", "Store exception.")]
    [InlineData("FailWithCause", "CauseIsProperty", "Cause is property.")]
    [InlineData("FailWithNumberMessage", "MessageIsNumber", "Message is number.")]
    public async Task Execute_Should_ReturnGraphQLError_When_ErrorIsNotInPayload(
        string step,
        string code,
        string message)
    {
        // arrange
        var executor = await CreateExecutorAsync("[MutationType]", $"public static {step} Change() => new();");

        // act
        var result = await executor.ExecuteAsync("mutation { change { int } }", TestContext.Current.CancellationToken);

        // assert
        Assert.DoesNotContain("errors", executor.Schema.ToString(), StringComparison.Ordinal);
        MatchGraphQLError(result, code, message);
    }

    // A wrapper that takes any step does not declare the errors of that step.
    [Theory]
    [InlineData("[MutationType]")]
    [InlineData("[Mutation]")]
    public async Task Execute_Should_ReturnGraphQLError_When_StepDoesNotDeclareError(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            attribute,
            "public static RunChild Change() => new(new LockWithMessage());");

        // act
        var result = await executor.ExecuteAsync("mutation { change { int } }", TestContext.Current.CancellationToken);

        // assert
        MatchGraphQLError(result, "ProjectLocked", "The step failed.");
    }

    // The payload has the error ProjectNotFound, and the step fails with a text.
    [Fact]
    public async Task Execute_Should_ReturnGraphQLError_When_OnlyOtherErrorIsInPayload()
    {
        // arrange
        var executor = await CreateExecutorAsync(
            "[MutationType]",
            "public static FailWithTextOrRecord Change(bool text) => new(text);");

        // act
        var result = await executor.ExecuteAsync(
            """
            mutation {
              change(input: { text: false }) { errors { __typename } }
            }
            """,
            TestContext.Current.CancellationToken);
        var textResult = await executor.ExecuteAsync(
            "mutation { change(input: { text: true }) { errors { __typename } } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "change": {
                  "errors": [
                    {
                      "__typename": "ProjectNotFound"
                    }
                  ]
                }
              }
            }
            """);
        MatchGraphQLError(textResult, "String", "The step failed.");
    }

    [Theory]
    [InlineData("[MutationType]")]
    [InlineData("[Mutation]")]
    public async Task Execute_Should_FormatOnlyValue_When_MutationHasIdAttribute(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            attribute,
            static builder => builder
                .AddMutationConventions()
                .AddGlobalObjectIdentification(registerNodeInterface: false),
            "[ID<Project>] public static GetProjectNumber GetNumber([ID<Project>] int id) => new(id);");

        // act
        var result = await executor.ExecuteAsync(
            """
            mutation {
              found: number(input: { id: "UHJvamVjdDox" }) { id errors { __typename } }
              missing: number(input: { id: "UHJvamVjdDoz" }) { id errors { ... on ProjectNotFound { id message } } }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "found": {
                  "id": "UHJvamVjdDox",
                  "errors": null
                },
                "missing": {
                  "id": null,
                  "errors": [
                    {
                      "id": 3,
                      "message": "Project not found."
                    }
                  ]
                }
              }
            }
            """);
    }

    [Theory]
    [InlineData("[MutationType]", true)]
    [InlineData("[MutationType]", false)]
    [InlineData("[Mutation]", true)]
    [InlineData("[Mutation]", false)]
    public async Task Execute_Should_ReturnPayloadErrors_When_ConventionsAreAddedBeforeOrAfterTypes(
        string attribute,
        bool isConfiguredFirst)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            static builder => builder.AddMutationConventions(),
            isConfiguredFirst,
            CreateMutations(attribute, ["public static GetProjectNumber Change(int id) => new(id);"]));

        // act
        var result = await executor.ExecuteAsync(
            "mutation { change(input: { id: 3 }) { errors { ... on ProjectNotFound { id message } } } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "change": {
                  "errors": [
                    {
                      "id": 3,
                      "message": "Project not found."
                    }
                  ]
                }
              }
            }
            """);
    }

    [Theory]
    [InlineData("[MutationType]")]
    [InlineData("[Mutation]")]
    public async Task Execute_Should_ReturnGraphQLError_When_ConventionsAreNotAdded(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(attribute, static _ => { }, s_projectMutations);

        // act
        var result = await executor.ExecuteAsync(
            """mutation { renameProject(id: 3, name: "Start") { name } }""",
            TestContext.Current.CancellationToken);

        // assert
        executor.Schema.MatchInlineSnapshot(
            """
            schema {
              query: Query
              mutation: Mutation
            }

            type Query {
              version: Int!
            }

            type Mutation {
              renameProject(id: Int!, name: String!): Project!
              archiveProject(id: Int!): Project!
              checkProject(id: Int!): Project!
              countProjects: Int!
            }

            type Project {
              id: Int!
              name: String!
            }
            """);
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Project not found.",
                  "path": [
                    "renameProject"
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

    [Theory]
    [InlineData("[MutationType]")]
    [InlineData("[Mutation]")]
    public async Task BuildSchema_Should_ApplyConventions_When_StepDeclaresErrors(string attribute)
    {
        // act
        var executor = await CreateExecutorAsync(
            attribute,
            static builder => builder.AddMutationConventions(applyToAllMutations: false),
            "public static GetProjectNumber GetNumber(int id) => new(id);",
            "public static CountProjects GetCount() => new();");
        var result = await executor.ExecuteAsync(
            "mutation { number(input: { id: 3 }) { errors { __typename } } count }",
            TestContext.Current.CancellationToken);

        // assert
        executor.Schema.MatchInlineSnapshot(
            """
            schema {
              query: Query
              mutation: Mutation
            }

            type Query {
              version: Int!
            }

            type Mutation {
              number(input: NumberInput!): NumberPayload!
              count: Int!
            }

            type NumberPayload {
              int: Int
              errors: [NumberError!]
            }

            type ProjectNotFound implements Error {
              message: String!
              id: Int!
            }

            interface Error {
              message: String!
            }

            union NumberError = ProjectNotFound

            input NumberInput {
              id: Int!
            }
            """);
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "number": {
                  "errors": [
                    {
                      "__typename": "ProjectNotFound"
                    }
                  ]
                },
                "count": 2
              }
            }
            """);
    }

    [Theory]
    [InlineData("[MutationType]")]
    [InlineData("[Mutation]")]
    public async Task Execute_Should_ReturnGraphQLError_When_ConventionIsDisabledOnField(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            attribute,
            "[UseMutationConvention(Disable = true)] public static GetProjectNumber GetNumber(int id) => new(id);");

        // act
        var result = await executor.ExecuteAsync("mutation { number(id: 3) }", TestContext.Current.CancellationToken);

        // assert
        Assert.Contains("  number(id: Int!): Int!\n", executor.Schema.ToString(), StringComparison.Ordinal);
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Project not found.",
                  "path": [
                    "number"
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

    [Theory]
    [InlineData("[MutationType]")]
    [InlineData("[Mutation]")]
    public async Task Execute_Should_UseNames_When_AttributeRenamesPayload(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            attribute,
            """
            [UseMutationConvention(PayloadFieldName = "number", PayloadErrorsFieldName = "problems")]
            public static GetProjectNumber Find(int id) => new(id);
            """);

        // act
        var result = await executor.ExecuteAsync(
            """
            mutation {
              found: find(input: { id: 1 }) { number problems { __typename } }
              missing: find(input: { id: 3 }) { number problems { __typename } }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "found": {
                  "number": 1,
                  "problems": null
                },
                "missing": {
                  "number": null,
                  "problems": [
                    {
                      "__typename": "ProjectNotFound"
                    }
                  ]
                }
              }
            }
            """);
    }

    private static void MatchGraphQLError(IExecutionResult result, string code, string message)
        => result.MatchInlineSnapshot(
            $$"""
            {
              "errors": [
                {
                  "message": "{{message}}",
                  "path": [
                    "change"
                  ],
                  "extensions": {
                    "code": "{{code}}"
                  }
                }
              ],
              "data": null
            }
            """);

    private static Task<IRequestExecutor> CreateExecutorAsync(string attribute, params string[] mutations)
        => CreateExecutorAsync(attribute, static builder => builder.AddMutationConventions(), mutations);

    private static Task<IRequestExecutor> CreateExecutorAsync(
        string attribute,
        Action<IRequestExecutorBuilder> configure,
        params string[] mutations)
        => CreateExecutorAsync(configure, isConfiguredFirst: false, CreateMutations(attribute, mutations));

    private static async Task<IRequestExecutor> CreateExecutorAsync(
        Action<IRequestExecutorBuilder> configure,
        bool isConfiguredFirst,
        string mutations)
    {
        var code = GeneratedCode.Create(Steps, mutations);
        var services = new ServiceCollection();
        services.AddFoam();
        var builder = services.AddGraphQL();
        if (isConfiguredFirst)
        {
            configure(builder);
        }
        code.AddTypes(builder, "BoardTypes");
        if (!isConfiguredFirst)
        {
            configure(builder);
        }
        return await builder.BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);
    }

    private static string CreateMutations(string attribute, string[] mutations)
    {
        const string usings =
            """
            using System;
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Relay;

            namespace Board;

            """;
        return attribute is "[MutationType]"
            ? $"{usings}[MutationType] public static partial class Mutations {{ {string.Join('\n', mutations)} }}"
            : $"{usings}public static class Mutations {{ [Mutation] {string.Join("\n[Mutation] ", mutations)} }}";
    }
}
