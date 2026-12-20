using HotChocolate.Configuration;
using HotChocolate.Types;
using HotChocolate.Types.Descriptors;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Execution.DependencyInjection;

public sealed class RequestExecutorBuilderExtensionsSchemaOptionsTests
{
    [Fact]
    public async Task ModifyOptions_ValidatePipelineOrder_False()
    {
        var interceptor = new OptionsInterceptor();

        await new ServiceCollection()
            .AddGraphQLServer()
            .AddType<Query>()
            .ModifyOptions(o => o.ValidatePipelineOrder = false)
            .TryAddTypeInterceptor(interceptor)
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(interceptor.Options.ValidatePipelineOrder);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ExecuteEmptySelectionSets_When_OptionsAreDefault()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var rootResult = await executor.ExecuteAsync("{ }", TestContext.Current.CancellationToken);
        var objectResult = await executor.ExecuteAsync("{ hero { } }", TestContext.Current.CancellationToken);

        // assert
        rootResult.MatchInlineSnapshot(
            """
            {
              "data": {}
            }
            """);
        objectResult.MatchInlineSnapshot(
            """
            {
              "data": {
                "hero": {}
              }
            }
            """);
    }

    [Fact]
    public async Task ConfigureSchema_Should_RejectEmptySelectionSets_When_Disabled()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
#pragma warning disable CS0618 // The obsolete option is under test.
                .ConfigureSchema(b => b.ModifyOptions(o => o.EnableEmptySelectionSets = false))
#pragma warning restore CS0618
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync("{ }", TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Operation 'Unnamed' has an empty selection set. Root types without selections are disallowed.",
                  "locations": [
                    {
                      "line": 1,
                      "column": 1
                    }
                  ],
                  "extensions": {
                    "operation": "Unnamed",
                    "type": "Query",
                    "specifiedBy": "https://spec.graphql.org/September2025/#sec-Field-Selections"
                  }
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task MakeExecutable_Should_RejectEmptySelectionSets_When_Disabled()
    {
        // arrange
        var schema =
            SchemaBuilder.New()
#pragma warning disable CS0618 // The obsolete option is under test.
                .ModifyOptions(o => o.EnableEmptySelectionSets = false)
#pragma warning restore CS0618
                .AddQueryType<Query>()
                .Create();
        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync("{ }", TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Operation 'Unnamed' has an empty selection set. Root types without selections are disallowed.",
                  "locations": [
                    {
                      "line": 1,
                      "column": 1
                    }
                  ],
                  "extensions": {
                    "operation": "Unnamed",
                    "type": "Query",
                    "specifiedBy": "https://spec.graphql.org/September2025/#sec-Field-Selections"
                  }
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task ModifyValidationOptions_Should_RejectEmptySelectionSets_When_Disabled()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
#pragma warning disable CS0618 // The obsolete option is under test.
                .ModifyValidationOptions(o => o.EnableEmptySelectionSets = false)
#pragma warning restore CS0618
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync("{ }", TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Operation 'Unnamed' has an empty selection set. Root types without selections are disallowed.",
                  "locations": [
                    {
                      "line": 1,
                      "column": 1
                    }
                  ],
                  "extensions": {
                    "operation": "Unnamed",
                    "type": "Query",
                    "specifiedBy": "https://spec.graphql.org/September2025/#sec-Field-Selections"
                  }
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task ModifyOptions_Should_RejectEmptySelectionSets_When_Disabled()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
#pragma warning disable CS0618 // The obsolete option is under test.
                .ModifyOptions(o => o.EnableEmptySelectionSets = false)
#pragma warning restore CS0618
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync("{ }", TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Operation 'Unnamed' has an empty selection set. Root types without selections are disallowed.",
                  "locations": [
                    {
                      "line": 1,
                      "column": 1
                    }
                  ],
                  "extensions": {
                    "operation": "Unnamed",
                    "type": "Query",
                    "specifiedBy": "https://spec.graphql.org/September2025/#sec-Field-Selections"
                  }
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task ModifyOptions_Should_MergeCovariantFields_When_CovariantMergingEnabled()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<ItemQuery>()
                .AddType<OptionalItem>()
                .AddType<RequiredItem>()
                .ModifyOptions(o => o.EnableCovariantFieldMerging = true)
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            """
            {
                items {
                    ... on OptionalItem {
                        label
                    }
                    ... on RequiredItem {
                        label
                    }
                }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "items": [
                  {
                    "label": null
                  },
                  {
                    "label": "required"
                  }
                ]
              }
            }
            """);
    }

    private sealed class OptionsInterceptor : TypeInterceptor
    {
        public IReadOnlySchemaOptions Options { get; private set; } = null!;

        internal override void OnBeforeCreateSchemaInternal(
            IDescriptorContext context,
            ISchemaBuilder schemaBuilder)
        {
            Options = context.Options;
        }
    }

    public class Query
    {
        public string Abc() => "abc";

        public Hero Hero() => new();
    }

    public class Hero
    {
        public string Name => "Luke";
    }

    public class ItemQuery
    {
        public IItem[] Items() => [new OptionalItem(), new RequiredItem()];
    }

    [InterfaceType("Item")]
    public interface IItem
    {
        string? Label { get; }
    }

    public class OptionalItem : IItem
    {
        public string? Label => null;
    }

    public class RequiredItem : IItem
    {
        public string Label => "required";
    }
}
