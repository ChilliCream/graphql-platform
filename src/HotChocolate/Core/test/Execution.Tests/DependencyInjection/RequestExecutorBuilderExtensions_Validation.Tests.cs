using HotChocolate.Language;
using HotChocolate.Tests;
using HotChocolate.Types;
using HotChocolate.Validation;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Execution.DependencyInjection;

public sealed class RequestExecutorBuilderExtensionsValidationTests
{
    [Fact]
    public void AddValidationVisitor_1_Builder_Is_Null()
    {
        void Fail() => RequestExecutorBuilderExtensions
            .AddValidationVisitor<MockVisitor>(null!);

        Assert.Throws<ArgumentNullException>(Fail);
    }

    [Fact]
    public void AddValidationVisitor_2_Builder_Is_Null()
    {
        void Fail() => RequestExecutorBuilderExtensions
            .AddValidationVisitor<MockVisitor>(
                null!,
                (_, _) => throw new NotImplementedException());

        Assert.Throws<ArgumentNullException>(Fail);
    }

    [Fact]
    public void AddValidationVisitor_2_Factory_Is_Null()
    {
        void Fail() => new ServiceCollection()
            .AddGraphQL()
            .AddValidationVisitor<MockVisitor>(null!);

        Assert.Throws<ArgumentNullException>(Fail);
    }

    [Fact]
    public void AddValidationRuler_1_Builder_Is_Null()
    {
        void Fail() => RequestExecutorBuilderExtensions
            .AddValidationRule<MockRule>(null!);

        Assert.Throws<ArgumentNullException>(Fail);
    }

    [Fact]
    public void AddValidationRule_2_Builder_Is_Null()
    {
        void Fail() => RequestExecutorBuilderExtensions
            .AddValidationRule<MockRule>(
                null!,
                (_, _) => throw new NotImplementedException());

        Assert.Throws<ArgumentNullException>(Fail);
    }

    [Fact]
    public void AddValidationRule_2_Factory_Is_Null()
    {
        void Fail() => new ServiceCollection()
            .AddGraphQL()
            .AddValidationRule<MockRule>(null!);

        Assert.Throws<ArgumentNullException>(Fail);
    }

    [Fact]
    public async Task DisableIntrospection_NotAllowed()
    {
        await new ServiceCollection()
            .AddGraphQLServer()
            .AddQueryType(d => d.Name("Query").Field("foo").Resolve("bar"))
            .DisableIntrospection()
            .ExecuteRequestAsync(
                OperationRequestBuilder
                    .New()
                    .SetDocument("{ __schema { description } }")
                    .Build(),
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task DisableIntrospection_NotAllowed_CustomMessage()
    {
        await new ServiceCollection()
            .AddGraphQLServer()
            .AddQueryType(d => d.Name("Query").Field("foo").Resolve("bar"))
            .DisableIntrospection()
            .ExecuteRequestAsync(
                OperationRequestBuilder
                    .New()
                    .SetDocument("{ __schema { description } }")
                    .SetIntrospectionNotAllowedMessage("Bar")
                    .Build(),
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task DisableIntrospection_True_NotAllowed()
    {
        await new ServiceCollection()
            .AddGraphQLServer()
            .AddQueryType(d => d.Name("Query").Field("foo").Resolve("bar"))
            .DisableIntrospection(disable: true)
            .ExecuteRequestAsync(
                OperationRequestBuilder
                    .New()
                    .SetDocument("{ __schema { description } }")
                    .Build(),
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task DisableIntrospection_False_Allowed()
    {
        await new ServiceCollection()
            .AddGraphQLServer()
            .AddQueryType(d => d.Name("Query").Field("foo").Resolve("bar"))
            .DisableIntrospection(disable: false)
            .ExecuteRequestAsync(
                OperationRequestBuilder
                    .New()
                    .SetDocument("{ __schema { description } }")
                    .Build(),
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task DisableIntrospection_Request_AllowIntrospection_Is_Allowed()
    {
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType(d => d.Name("Query").Field("foo").Resolve("bar"))
                .DisableIntrospection()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var results = new List<string>();

        var result =
            await executor.ExecuteAsync(
                OperationRequestBuilder
                    .New()
                    .SetDocument("{ __schema { description } }")
                    .AllowIntrospection()
                    .Build(),
                TestContext.Current.CancellationToken);
        results.Add(result.ToJson());

        result =
            await executor.ExecuteAsync(
                OperationRequestBuilder
                    .New()
                    .SetDocument("{ __schema { description } }")
                    .Build(),
                TestContext.Current.CancellationToken);
        results.Add(result.ToJson());

        results.MatchSnapshot();
    }

    [Fact]
    public void SetMaxAllowedValidationErrors_Builder_Is_Null()
    {
        void Fail()
            => RequestExecutorBuilderExtensions.SetMaxAllowedValidationErrors(null!, 6);

        Assert.Throws<ArgumentNullException>(Fail);
    }

    [Fact]
    public void ModifyValidationOptions_Should_Throw_When_BuilderIsNull()
    {
        // arrange
        void Fail()
            => RequestExecutorBuilderExtensions.ModifyValidationOptions(null!, _ => { });

        // act & assert
        Assert.Throws<ArgumentNullException>(Fail);
    }

    [Fact]
    public void ModifyValidationOptions_Should_Throw_When_ConfigureIsNull()
    {
        // arrange
        void Fail() => new ServiceCollection()
            .AddGraphQL()
            .ModifyValidationOptions(null!);

        // act & assert
        Assert.Throws<ArgumentNullException>(Fail);
    }

    [Fact]
    public async Task ModifyValidationOptions_Should_ApplyOptions_When_Configured()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(d => d.Name("Query").Field("foo").Resolve("bar"))
            .ModifyValidationOptions(o => o.MaxAllowedErrors = 1)
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ a b c }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The field 'a' does not exist on the type 'Query'.",
                  "locations": [
                    {
                      "line": 1,
                      "column": 3
                    }
                  ],
                  "extensions": {
                    "type": "Query",
                    "field": "a",
                    "responseName": "a",
                    "specifiedBy": "https://spec.graphql.org/September2025/#sec-Field-Selections"
                  }
                }
              ]
            }
            """);
    }

    public class MockVisitor : DocumentValidatorVisitor;

    public class MockRule : IDocumentValidatorRule
    {
        public ushort Priority => ushort.MaxValue;
        public bool IsCacheable => true;

        public void Validate(DocumentValidatorContext context, DocumentNode document)
        {
            throw new NotImplementedException();
        }
    }
}
