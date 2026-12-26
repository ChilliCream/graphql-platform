using CookieCrumble;
using HotChocolate.Execution;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.HotChocolate.Tests;

public sealed partial class ResolverResultTests
{
    // Each text and number that must not reach the client is "secret" or 7041.
    private const string FailingSteps =
        """
        using System;
        using System.Collections.Generic;
        using System.Runtime.CompilerServices;
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;
        using static Board.Steps;

        namespace Board;

        public sealed record AccessDenied(string Message);

        public sealed record ProjectLocked(string? Message);

        public abstract record Problem(string Message);

        public sealed record QuotaExceeded(int Limit) : Problem($"The limit is {Limit}.");

        public interface IConflict
        {
            string Message { get; }
        }

        public interface INameConflict : IConflict;

        public sealed record NameTaken(string Message) : INameConflict;

        public interface ICause
        {
            string Message { get; }
        }

        public interface IConflictWithCause : IConflict, ICause;

        public sealed record NameTakenByOther(string Message) : IConflictWithCause;

        public sealed record SecretFound(string Secret, int Number);

        public sealed record Missing<T>(T Secret);

        public enum StoreProblem
        {
            Closed = 7041
        }

        public record AnyShelfError(string Secret);

        public record ShelfMissing(string Secret) : AnyShelfError(Secret);

        public sealed record TopShelfMissing(string Message) : ShelfMissing(Message);

        public sealed record ShelfLocked(string Message) : AnyShelfError(Message);

        public sealed record MessageIsInternal
        {
            internal string Message => "secret";
        }

        public sealed record MessageIsNumber
        {
            public int Message => 7041;
        }

        public sealed record MessageIsStatic
        {
            public static string Message => "secret";
        }

        public sealed record MessageIsHidden(int Number) : Problem("secret")
        {
            public new int Message => Number;
        }

        public sealed record MessageThrows
        {
            public string Message => throw new InvalidOperationException("secret");
        }

        public sealed record MessageIsWriteOnly
        {
            private string _message = "secret";

            public string Message { set => _message = value; }
        }

        public sealed record MessageHasPrivateGetter
        {
            public string Message { private get; init; } = "secret";
        }

        public sealed record MessageIsField
        {
            public readonly string Message = "secret";
        }

        public sealed record MessageIsExplicit : IConflict
        {
            string IConflict.Message => "secret";
        }

        public sealed record TextIsOverridden
        {
            public override string ToString() => "secret";
        }

        public sealed record CauseIsProperty(Exception Cause);

        public sealed record CauseIsField
        {
            public readonly Exception Cause = new InvalidOperationException("secret");
        }

        public sealed class StoreException(string message)
            : Exception(message, new InvalidOperationException("secret"));

        public sealed class NewMessageException : Exception
        {
            public new string Message => "secret";
        }

        public sealed class ConflictException(string message) : Exception(message), INameConflict;

        file sealed record ShelfOnFire(string Secret) : AnyShelfError(Secret);

        public static class Shelves
        {
            public static AnyShelfError FindFire() => new ShelfOnFire("secret");

            public static AnyShelfError FindError() => new ShelfLocked("secret");

            public static ShelfMissing FindMissing() => new TopShelfMissing("secret");
        }

        [CompilerGenerated]
        public sealed record ToolError(string Message)
        {
            public sealed record Nested(string Message);
        }

        // Objects whose type has no name in the source, and one whose type is marked like them.
        public static class Unnamed
        {
            public static object Find(string kind)
                => kind switch
                {
                    "anonymous" => new { Message = "secret" },
                    "array" => new[] { new { Message = "secret" } },
                    "closure" => FindClosure(),
                    "iterator" => FindIterator(),
                    "async iterator" => FindAsyncIterator(),
                    "collection" => FindCollection(),
                    _ => new ToolError("secret")
                };

            private static object FindClosure()
            {
                Func<string> read = static () => "secret";
                return read.Target!;
            }

            private static object FindIterator()
            {
                return Secrets();

                static IEnumerable<string> Secrets()
                {
                    yield return "secret";
                }
            }

            private static async IAsyncEnumerable<string> FindAsyncIterator()
            {
                await Task.Yield();
                yield return "secret";
            }

            private static IReadOnlyList<string> FindCollection() => ["secret"];
        }

        [Step]
        public readonly partial record struct FindOptionalProject(int Id)
        {
            private Result<Project?> Execute() => Id is 1 ? Ok<Project?>(null) : Error(new ProjectNotFound(Id));
        }

        [Step]
        public readonly partial record struct FailWithMessage
        {
            private Result<int> Execute() => Error(new AccessDenied("You cannot read project 3."));
        }

        [Step]
        public readonly partial record struct FailWithNullMessage
        {
            private Result<int> Execute() => Error(new ProjectLocked(null));
        }

        [Step]
        public readonly partial record struct FailWithEmptyMessage
        {
            private Result<int> Execute() => Error(new ProjectLocked(""));
        }

        [Step]
        public readonly partial record struct FailWithBlankMessage
        {
            private Result<int> Execute() => Error(new ProjectLocked(" \t\n"));
        }

        [Step]
        public readonly partial record struct FailWithInheritedMessage
        {
            private Result<int> Execute() => Error(new QuotaExceeded(5));
        }

        [Step]
        public readonly partial record struct FailWithMessageOfInterface
        {
            private Result<int> Execute() => Error<INameConflict>(new NameTaken("The name is taken."));
        }

        [Step]
        public readonly partial record struct FailWithTwoInheritedMessages
        {
            private Result<int> Execute() => Error<IConflictWithCause>(new NameTakenByOther("secret"));
        }

        [Step]
        public readonly partial record struct FailWithProperties
        {
            private Result<int> Execute() => Error(new SecretFound("secret", 7041));
        }

        [Step]
        public readonly partial record struct FailWithGenericError
        {
            private Result<int> Execute() => Error(new Missing<string>("secret"));
        }

        [Step]
        public readonly partial record struct FailWithEnum
        {
            private Result<int> Execute() => Error(StoreProblem.Closed);
        }

        [Step]
        public readonly partial record struct FailWithDerivedError
        {
            private Result<int> Execute() => Error<AnyShelfError>(new TopShelfMissing("secret"));
        }

        [Step]
        public readonly partial record struct FailWithInternalMessage
        {
            private Result<int> Execute() => Error(new MessageIsInternal());
        }

        [Step]
        public readonly partial record struct FailWithNumberMessage
        {
            private Result<int> Execute() => Error(new MessageIsNumber());
        }

        [Step]
        public readonly partial record struct FailWithStaticMessage
        {
            private Result<int> Execute() => Error(new MessageIsStatic());
        }

        [Step]
        public readonly partial record struct FailWithHiddenMessage
        {
            private Result<int> Execute() => Error(new MessageIsHidden(7041));
        }

        [Step]
        public readonly partial record struct FailWithException
        {
            private Result<int> Execute() => Error(new StoreException("secret"));
        }

        [Step]
        public readonly partial record struct FailWithWriteOnlyMessage
        {
            private Result<int> Execute() => Error(new MessageIsWriteOnly());
        }

        [Step]
        public readonly partial record struct FailWithPrivateGetter
        {
            private Result<int> Execute() => Error(new MessageHasPrivateGetter());
        }

        [Step]
        public readonly partial record struct FailWithMessageField
        {
            private Result<int> Execute() => Error(new MessageIsField());
        }

        [Step]
        public readonly partial record struct FailWithExplicitMessage
        {
            private Result<int> Execute() => Error(new MessageIsExplicit());
        }

        [Step]
        public readonly partial record struct FailWithOverriddenText
        {
            private Result<int> Execute() => Error(new TextIsOverridden());
        }

        [Step]
        public readonly partial record struct FailWithCauseProperty
        {
            private Result<int> Execute() => Error(new CauseIsProperty(new InvalidOperationException("secret")));
        }

        [Step]
        public readonly partial record struct FailWithCauseField
        {
            private Result<int> Execute() => Error(new CauseIsField());
        }

        [Step]
        public readonly partial record struct FailWithNewMessageException
        {
            private Result<int> Execute() => Error(new NewMessageException());
        }

        [Step]
        public readonly partial record struct FailWithExceptionAsInterface
        {
            private Result<int> Execute() => Error<INameConflict>(new ConflictException("secret"));
        }

        [Step]
        public readonly partial record struct FailWithExceptionAsBase
        {
            private Result<int> Execute() => Error<Exception>(new StoreException("secret"));
        }

        [Step]
        public sealed partial record FailWithFileLocalError
        {
            private IStep<int> Execute() => CheckShelf(true).MapError(_ => Shelves.FindFire());
        }

        [Step]
        public readonly partial record struct FailWithText
        {
            private Result<int> Execute() => Error("secret");
        }

        [Step]
        public readonly partial record struct FailWithNumber
        {
            private Result<int> Execute() => Error(7041L);
        }

        [Step]
        public readonly partial record struct FailWithArray
        {
            private Result<int> Execute() => Error(new[] { "secret" });
        }

        [Step]
        public readonly partial record struct FailWithGenericArray
        {
            private Result<int> Execute() => Error(new[] { new Missing<string>("secret") });
        }

        [Step]
        public readonly partial record struct FailWithNestedError
        {
            private Result<int> Execute() => Error(new ToolError.Nested("secret"));
        }

        [Step]
        public sealed partial record FailWithUnnamedError(string Kind)
        {
            private IStep<int> Execute() => CheckShelf(true).MapError(_ => Unnamed.Find(Kind));
        }

        [Step]
        public readonly partial record struct FailWithTuple
        {
            private Result<int> Execute() => Error(("secret", 7041));
        }

        [Step]
        public readonly partial record struct CheckShelf(bool Fails)
        {
            private Result<int> Execute() => Fails ? Error("secret") : Ok(1);
        }

        [Step]
        public sealed partial record FailWithMappedError(bool First)
        {
            private IStep<int> Execute()
                => from first in CheckShelf(First).MapError(_ => Shelves.FindError())
                   from second in CheckShelf(true).MapError(_ => Shelves.FindMissing())
                   select second;
        }

        [Step]
        public sealed partial record RunChild(IStep<int> Child)
        {
            private IStep<int> Execute() => Child;
        }

        [Step]
        public readonly partial record struct Throw
        {
            private int Execute() => throw new InvalidOperationException("secret");
        }

        [Step]
        public readonly partial record struct FailWithThrowingMessage
        {
            private Result<int> Execute() => Error(new MessageThrows());
        }
        """;

    [Theory]
    [InlineData("[QueryType]")]
    [InlineData("[Query]")]
    public async Task Execute_Should_ReturnCodeAndMessage_When_StepFailsWithDeclaredError(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            attribute,
            "public static GetProjectById GetProject(int id) => new(id);");

        // act
        var result = await executor.ExecuteAsync("{ project(id: 3) { name } }", TestContext.Current.CancellationToken);

        // assert
        executor.Schema.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query {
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

    [Theory]
    [InlineData("[QueryType]")]
    [InlineData("[Query]")]
    public async Task Execute_Should_KeepSibling_When_NullableFieldFails(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            attribute,
            "public static FindOptionalProject GetOptionalProject(int id) => new(id);",
            "public static GetProjectById GetProject(int id) => new(id);");

        // act
        var result = await executor.ExecuteAsync(
            "{ optionalProject(id: 3) { name } project(id: 1) { name } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Project not found.",
                  "path": [
                    "optionalProject"
                  ],
                  "extensions": {
                    "code": "ProjectNotFound"
                  }
                }
              ],
              "data": {
                "optionalProject": null,
                "project": {
                  "name": "Launch"
                }
              }
            }
            """);
    }

    [Theory]
    [InlineData("[QueryType]", "FailWithMessage", "AccessDenied", "You cannot read project 3.")]
    [InlineData("[Query]", "FailWithMessage", "AccessDenied", "You cannot read project 3.")]
    [InlineData("[QueryType]", "FailWithNullMessage", "ProjectLocked", "Project locked.")]
    [InlineData("[Query]", "FailWithNullMessage", "ProjectLocked", "Project locked.")]
    [InlineData("[QueryType]", "FailWithEmptyMessage", "ProjectLocked", "Project locked.")]
    [InlineData("[QueryType]", "FailWithBlankMessage", "ProjectLocked", "Project locked.")]
    [InlineData("[QueryType]", "FailWithInheritedMessage", "QuotaExceeded", "The limit is 5.")]
    [InlineData("[QueryType]", "FailWithMessageOfInterface", "INameConflict", "The name is taken.")]
    public Task Execute_Should_SendMessageOfError_When_ErrorHasMessage(
        string attribute,
        string step,
        string code,
        string message)
        => AssertErrorAsync(attribute, $"public static {step} GetNumber() => new();", code, message);

    [Theory]
    [InlineData("FailWithProperties", "SecretFound", "Secret found.")]
    [InlineData("FailWithGenericError", "Missing", "Missing.")]
    [InlineData("FailWithEnum", "StoreProblem", "Store problem.")]
    [InlineData("FailWithDerivedError", "AnyShelfError", "Any shelf error.")]
    [InlineData("FailWithInternalMessage", "MessageIsInternal", "Message is internal.")]
    [InlineData("FailWithNumberMessage", "MessageIsNumber", "Message is number.")]
    [InlineData("FailWithStaticMessage", "MessageIsStatic", "Message is static.")]
    [InlineData("FailWithHiddenMessage", "MessageIsHidden", "Message is hidden.")]
    [InlineData("FailWithWriteOnlyMessage", "MessageIsWriteOnly", "Message is write only.")]
    [InlineData("FailWithPrivateGetter", "MessageHasPrivateGetter", "Message has private getter.")]
    [InlineData("FailWithMessageField", "MessageIsField", "Message is field.")]
    [InlineData("FailWithExplicitMessage", "MessageIsExplicit", "Message is explicit.")]
    [InlineData("FailWithOverriddenText", "TextIsOverridden", "Text is overridden.")]
    [InlineData("FailWithCauseProperty", "CauseIsProperty", "Cause is property.")]
    [InlineData("FailWithCauseField", "CauseIsField", "Cause is field.")]
    [InlineData("FailWithException", "StoreException", "Store exception.")]
    [InlineData("FailWithNewMessageException", "NewMessageException", "New message exception.")]
    [InlineData("FailWithExceptionAsInterface", "INameConflict", "Name conflict.")]
    [InlineData("FailWithTwoInheritedMessages", "IConflictWithCause", "Conflict with cause.")]
    [InlineData("FailWithExceptionAsBase", "Exception", "Exception.")]
    [InlineData("FailWithFileLocalError", "AnyShelfError", "Any shelf error.")]
    [InlineData("FailWithText", "String", "The step failed.")]
    [InlineData("FailWithNumber", "Int64", "The step failed.")]
    [InlineData("FailWithArray", "String[]", "The step failed.")]
    [InlineData("FailWithGenericArray", "Missing[]", "The step failed.")]
    [InlineData("FailWithTuple", "ValueTuple", "The step failed.")]
    public Task Execute_Should_NotSendValueOfError_When_ErrorHasNoMessage(string step, string code, string message)
        => AssertErrorAsync("[QueryType]", $"public static {step} GetNumber() => new();", code, message);

    // The composition declares AnyShelfError and ShelfMissing, which is derived from it. The steps fail with a
    // ShelfLocked and a TopShelfMissing.
    [Theory]
    [InlineData("true", "AnyShelfError", "Any shelf error.")]
    [InlineData("false", "ShelfMissing", "Shelf missing.")]
    public Task Execute_Should_UseClosestDeclaredError_When_StepReturnsDerivedError(
        string first,
        string code,
        string message)
        => AssertErrorAsync(
            "[QueryType]",
            $"public static FailWithMappedError GetNumber() => new({first});",
            code,
            message);

    [Theory]
    [InlineData("FailWithMessage", "AccessDenied")]
    [InlineData("FailWithProperties", "SecretFound")]
    [InlineData("FailWithGenericError", "Missing")]
    [InlineData("FailWithText", "String")]
    [InlineData("FailWithException", "StoreException")]
    [InlineData("FailWithArray", "String[]")]
    [InlineData("FailWithGenericArray", "Missing[]")]
    // The type is nested in a type with [CompilerGenerated] and has its own name.
    [InlineData("FailWithNestedError", "Nested")]
    // The name of a file-local type at run time contains the name of its file.
    [InlineData("FailWithFileLocalError", "ShelfOnFire")]
    public Task Execute_Should_SendOnlyCode_When_StepDoesNotDeclareError(string child, string code)
        => AssertErrorAsync(
            "[QueryType]",
            $"public static RunChild GetNumber() => new(new {child}());",
            code,
            "The step failed.");

    [Theory]
    [InlineData("anonymous")]
    [InlineData("array")]
    [InlineData("closure")]
    [InlineData("iterator")]
    [InlineData("async iterator")]
    [InlineData("collection")]
    [InlineData("marked")]
    public async Task Execute_Should_SendNoCode_When_CompilerNamedTypeOfError(string kind)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            "[QueryType]",
            $"public static RunChild GetNumber() => new(new FailWithUnnamedError(\"{kind}\"));");

        // act
        var result = await executor.ExecuteAsync("{ number }", TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The step failed.",
                  "path": [
                    "number"
                  ]
                }
              ],
              "data": null
            }
            """);
    }

    [Theory]
    [InlineData("Throw")]
    [InlineData("FailWithThrowingMessage")]
    public async Task Execute_Should_HideException_When_StepOrMessageThrows(string step)
    {
        // arrange
        var executor = await CreateExecutorAsync("[QueryType]", $"public static {step} GetNumber() => new();");

        // act
        var result = await executor.ExecuteAsync("{ number }", TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "number"
                  ]
                }
              ],
              "data": null
            }
            """);
    }

    [Fact]
    public async Task Execute_Should_PassCodeToErrorFilter_When_StepFails()
    {
        // arrange
        var executor = await CreateExecutorAsync(
            "[QueryType]",
            static services => services.AddGraphQL().AddErrorFilter(static error =>
                error.Code is "ProjectNotFound" ? error.WithMessage("There is no such project.") : error),
            "public static GetProjectById GetProject(int id) => new(id);");

        // act
        var result = await executor.ExecuteAsync("{ project(id: 3) { name } }", TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "There is no such project.",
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

    // The conventions add the Error interface to every schema.
    [Theory]
    [InlineData("[QueryType]")]
    [InlineData("[Query]")]
    public async Task Execute_Should_KeepFieldPlain_When_QueryConventionsAreAdded(string attribute)
    {
        // arrange
        var executor = await CreateExecutorAsync(
            attribute,
            static services => services.AddGraphQL().AddQueryConventions(),
            "public static GetProjectById GetProject(int id) => new(id);");

        // act
        var result = await executor.ExecuteAsync("{ project(id: 3) { name } }", TestContext.Current.CancellationToken);

        // assert
        executor.Schema.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query {
              project(id: Int!): Project!
            }

            type Project {
              id: Int!
              name: String!
            }

            interface Error {
              message: String!
            }
            """);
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

    private static async Task AssertErrorAsync(string attribute, string resolver, string code, string message)
    {
        // arrange
        var executor = await CreateExecutorAsync(attribute, resolver);

        // act
        var result = await executor.ExecuteAsync("{ number }", TestContext.Current.CancellationToken);

        // assert
        MatchError(result, code, message);
    }

    private static void MatchError(IExecutionResult result, string code, string message)
        => result.MatchInlineSnapshot(
            $$"""
            {
              "errors": [
                {
                  "message": "{{message}}",
                  "path": [
                    "number"
                  ],
                  "extensions": {
                    "code": "{{code}}"
                  }
                }
              ],
              "data": null
            }
            """);
}
