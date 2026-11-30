using HotChocolate.Execution;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion.Execution.Introspection;

public sealed class InputFieldsIntrospectionTests : FusionTestBase
{
    [Fact]
    public async Task Introspect_Should_RespectIncludeDeprecated_When_InputFieldIsDeprecated()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddHttpClient();
        services
            .AddGraphQLGateway()
            .AddInMemoryConfiguration(
                ComposeSchemaDocument(
                    defaultListSize: 1,
                    """
                    type Query {
                        field(input: FooInput): String
                    }

                    input FooInput {
                        deprecatedField: String @deprecated(reason: "old")
                        normalField: String
                    }
                    """))
            .UseDefaultPipeline();

        var executor = await services
            .BuildServiceProvider()
            .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    {
                        __type(name: "FooInput") {
                            included: inputFields(includeDeprecated: true) {
                                name
                                isDeprecated
                                deprecationReason
                            }
                            excluded: inputFields {
                                name
                            }
                        }
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "__type": {
                  "included": [
                    {
                      "name": "deprecatedField",
                      "isDeprecated": true,
                      "deprecationReason": "old"
                    },
                    {
                      "name": "normalField",
                      "isDeprecated": false,
                      "deprecationReason": null
                    }
                  ],
                  "excluded": [
                    {
                      "name": "normalField"
                    }
                  ]
                }
              }
            }
            """);
    }
}
