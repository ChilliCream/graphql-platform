using System.Reflection;
using HotChocolate.Configuration;
using HotChocolate.Execution;
using HotChocolate.Tests;
using HotChocolate.Types.Descriptors;
using HotChocolate.Types.Descriptors.Configurations;
using HotChocolate.Types.Relay;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Types;

public sealed partial class AnnotationBasedMutations
{
    [Fact]
    public async Task SimpleMutation_Inferred()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<SimpleMutation>()
                .AddMutationConventions(
                    new MutationConventionOptions { ApplyToAllMutations = true })
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutation_Inferred_With_ErrorObj()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<SimpleMutationWithErrorObj>()
                .AddMutationConventions()
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutation_Inferred_Global_Errors()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<SimpleMutation>()
                .AddMutationConventions()
                .AddMutationErrorConfiguration<CustomErrorConfig>()
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutation_Inferred_Global_Errors_Execute()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<SimpleMutation>()
                .AddMutationConventions()
                .AddMutationErrorConfiguration<CustomErrorConfig>()
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                      doSomething(input: { something: "abc" }) {
                        string
                        errors {
                            __typename
                            ... on Error {
                                message
                            }
                        }
                      }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutation_Inferred_Query_Field_Stays_NonNull()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType(d => d.Field("abc").Resolve("def"))
                .AddMutationType<SimpleMutation>()
                .AddMutationConventions()
                .AddQueryFieldToMutationPayloads()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutationReturnList_Inferred()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<SimpleMutationReturnList>()
                .AddMutationConventions(
                    new MutationConventionOptions { ApplyToAllMutations = true })
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutationReturnList_Inferred_Execute()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<SimpleMutationReturnList>()
                .AddMutationConventions(
                    new MutationConventionOptions { ApplyToAllMutations = true })
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                      doSomething(input: { something: "abc" }) {
                        string
                      }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutation_Inferred_With_QueryField()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType(d => d.Field("abc").Resolve("def"))
                .AddMutationType<SimpleMutation>()
                .AddMutationConventions(
                    new MutationConventionOptions { ApplyToAllMutations = true })
                .AddQueryFieldToMutationPayloads()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutationExtension_Inferred()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType()
                .AddTypeExtension<SimpleMutationExtension>()
                .AddMutationConventions(
                    new MutationConventionOptions { ApplyToAllMutations = true })
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutationExtension_Inferred_Execute()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType()
                .AddTypeExtension<SimpleMutationExtension>()
                .AddMutationConventions(
                    new MutationConventionOptions { ApplyToAllMutations = true })
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: { something: "abc" }) {
                            string
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleJsonMutationExtension_Inferred_Execute()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType()
                .AddTypeExtension<SimpleJsonMutationExtension>()
                .AddMutationConventions(
                    new MutationConventionOptions { ApplyToAllMutations = true })
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: { something: 10 }) {
                            string
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Ensure_That_Directive_Middleware_Play_Nice()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType()
                .AddTypeExtension<SimpleMutationExtension>()
                .AddDirectiveType(
                    d =>
                    {
                        d.Name("foo");
                        d.Location(DirectiveLocation.Field);
                        d.Use(
                            (next, _) => async context =>
                            {
                                // this is just a dummy middleware
                                await next(context);
                            });
                    })
                .AddMutationConventions(
                    new MutationConventionOptions { ApplyToAllMutations = true })
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: { something: "abc" }) @foo {
                            string
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutation_Inferred_MutationAttributeOnQuery()
    {
        async Task Error()
            => await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<QueryWithMutationAnnotation>()
                .AddMutationType<SimpleMutation>()
                .AddMutationConventions(true)
                .BuildSchemaAsync();

        await Assert.ThrowsAsync<SchemaException>(Error);
    }

    [Fact]
    public async Task SimpleMutation_Inferred_Execute()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<SimpleMutation>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                      doSomething(input: { something: "abc" }) {
                        string
                      }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutation_Inferred_With_Single_Error()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<SimpleMutationWithSingleError>()
                .AddMutationConventions(
                    new MutationConventionOptions { ApplyToAllMutations = true })
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutation_Inferred_With_Single_Error_Query_Field_Stays_Non_Null()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType(d => d.Field("abc").Resolve("def"))
                .AddMutationType<SimpleMutationWithSingleError>()
                .AddMutationConventions()
                .AddQueryFieldToMutationPayloads()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutation_Inferred_With_Single_Error_Execute()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<SimpleMutationWithSingleError>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: { something: "abc" }) {
                            string
                            errors {
                                ... on CustomError {
                                    message
                                }
                            }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutation_Inferred_With_Two_Errors()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<SimpleMutationWithTwoErrors>()
                .AddMutationConventions(
                    new MutationConventionOptions { ApplyToAllMutations = true })
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutation_Inferred_Defaults()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<SimpleMutationWithSingleError>()
                .AddMutationConventions(
                    new MutationConventionOptions
                    {
                        InputArgumentName = "inputArgument",
                        InputTypeNamePattern = "{MutationName}In",
                        PayloadTypeNamePattern = "{MutationName}Out",
                        PayloadErrorTypeNamePattern = "{MutationName}Fault",
                        ApplyToAllMutations = true
                    })
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutation_Inferred_Attribute()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<SimpleMutationAttribute>()
                .AddMutationConventions(
                    new MutationConventionOptions { ApplyToAllMutations = true })
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutation_Attribute()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<SimpleMutationAttribute>()
                .AddMutationConventions(false)
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutation_Attribute_OptOut()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<SimpleMutationAttributeOptOut>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutation_Override_Payload()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<SimpleMutationPayloadOverride>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutation_Override_Payload_WithError()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddCostAnalyzer()
                .ModifyCostOptions(o => o.DefaultListSize = 1)
                .AddMutationType<SimpleMutationPayloadOverrideWithError>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("Query", schema.QueryType.Name);
        schema.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutation_Override_Input()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<SimpleMutationInputOverride>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task SimpleMutation_Add_Error_Via_Type_Interceptor()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<SimpleMutationInputOverride>()
                .TryAddTypeInterceptor<SimpleMutation_ErrorViaTypeInterceptor>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task MultipleArgumentMutation_Inferred()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MultipleArgumentMutation>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task Allow_Payload_Result_Field_To_Be_Null()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithInputPayload>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: { userId: 1 }) {
                            user { name }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Allow_Id_Middleware()
    {
        var id = TestHelper.EncodeId("Foo", new Guid("aaf5f036-948e-444d-ada5-36e6513d52cd"));

        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithIds>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .AddGlobalObjectIdentification()
                .ExecuteRequestAsync(
                    OperationRequestBuilder
                        .New()
                        .SetDocument(
                            """
                            mutation($id: ID!) {
                                doSomething(input: {
                                    id: $id
                                }) {
                                    user { name id }
                                }
                            }
                            """)
                        .SetVariableValues(new Dictionary<string, object?> { { "id", id } })
                        .Build(),
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Allow_Id_Middleware2()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithIds2>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .AddGlobalObjectIdentification()
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: {
                            id: "Rm9vCmdhYWY1ZjAzNjk0OGU0NDRkYWRhNTM2ZTY1MTNkNTJjZA=="
                        }) {
                            user { name id }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Allow_InputObject_Middleware()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithInputObject>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: {
                            test: {
                                name: "foo"
                            }
                        }) {
                            user { name }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_1()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithUnionResult1>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: {
                            something: "abc"
                        }) {
                            errors { ... on Error { message } }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_1_Schema()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithUnionResult1>()
                .AddMutationConventions()
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_2()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithUnionResult2>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: {
                            something: "abc"
                        }) {
                            string
                            errors { ... on Error { message } }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_2_Task()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType()
                .AddTypeExtension<MutationWithUnionResult2_Task>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: {
                            something: "abc"
                        }) {
                            string
                            errors { ... on Error { message } }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_2_Success()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithUnionResult2_Success>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: {
                            something: "abc"
                        }) {
                            string
                            errors { ... on Error { message } }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_2_Schema()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithUnionResult2>()
                .AddMutationConventions()
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_2_Task_Schema()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType()
                .AddTypeExtension<MutationWithUnionResult2_Task>()
                .AddMutationConventions()
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_2_Error_Name_Collision()
    {
        async Task Error() => await new ServiceCollection()
            .AddGraphQL()
            .AddMutationType<MutationWithErrorCollision>()
            .AddMutationConventions()
            .ModifyOptions(o => o.StrictValidation = false)
            .BuildSchemaAsync();

        var exception = await Assert.ThrowsAsync<SchemaException>(Error);

        exception.Message.MatchSnapshot();
    }

    [Fact]
    public async Task Error_Type_With_IList_Property_Should_Be_Treated_As_List()
    {
        // arrange & act
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithIListError>()
                .AddMutationConventions()
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        var errorType = schema.Types.GetType<ObjectType>("ErrorWithCodes");
        Assert.Equal("[Int!]!", errorType.Fields["codes"].Type.ToString());
        Assert.False(schema.Types.TryGetType<InterfaceType>("IListOfInt32", out _));
    }

    [Fact]
    public async Task Union_Result_3()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithUnionResult3>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: {
                            something: "abc"
                        }) {
                            string
                            errors { ... on Error { message } }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_3_Success()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithUnionResult3_Success>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: {
                            something: "abc"
                        }) {
                            string
                            errors { ... on Error { message } }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_3_Schema()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithUnionResult3>()
                .AddMutationConventions()
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_4()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithUnionResult4>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: {
                            something: "abc"
                        }) {
                            string
                            errors { ... on Error { message } }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_4_Success()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithUnionResult4_Success>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: {
                            something: "abc"
                        }) {
                            string
                            errors { ... on Error { message } }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_4_Schema()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithUnionResult4>()
                .AddMutationConventions()
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_5()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithUnionResult5>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: {
                            something: "abc"
                        }) {
                            string
                            errors { ... on Error { message } }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_5_Success()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithUnionResult5_Success>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: {
                            something: "abc"
                        }) {
                            string
                            errors { ... on Error { message } }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_5_Schema()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithUnionResult5>()
                .AddMutationConventions()
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_6()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithUnionResult6>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: {
                            something: "abc"
                        }) {
                            string
                            errors { ... on Error { message } }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_6_Success()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithUnionResult6_Success>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: {
                            something: "abc"
                        }) {
                            string
                            errors { ... on Error { message } }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_6_Schema()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithUnionResult6>()
                .AddMutationConventions()
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_7()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithUnionResult7>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: {
                            something: "abc"
                        }) {
                            string
                            errors { ... on Error { message } }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_7_Success()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithUnionResult7_Success>()
                .AddMutationConventions(true)
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: {
                            something: "abc"
                        }) {
                            string
                            errors { ... on Error { message } }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Union_Result_7_Schema()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithUnionResult7>()
                .AddMutationConventions()
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task Payload_Override_With_Errors()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithPayloadOverride>()
                .AddMutationConventions()
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task Payload_Override_With_Errors_Execution_On_Success()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithPayloadOverride>()
                .AddMutationConventions()
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething2(input: { userId: 1 }) {
                            userId
                            errors {
                                __typename
                            }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Payload_Override_With_Errors_Execution_On_Error()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithPayloadOverride>()
                .AddMutationConventions()
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething2(input: { userId: null }) {
                            userId
                            errors {
                                __typename
                            }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Query_Filed_Stays_NonNull()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType(d => d.Field("abc").Resolve("def"))
                .AddMutationType<MutationWithPayloadOverride>()
                .AddMutationConventions()
                .AddQueryFieldToMutationPayloads()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task List_Return_Type()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType(d => d.Field("abc").Resolve("def"))
                .AddMutationType<ListReturnMutation>()
                .AddMutationConventions()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task Mutation_Aggregate_Error_Not_Mapped()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType(d => d.Field("abc").Resolve("def"))
                .AddMutationType<MutationAggregateError>()
                .AddMutationConventions()
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething2(input: { userId: 1 }) {
                            userId
                            errors {
                                __typename
                            }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task Mutation_With_Optional_Args()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType(d => d.Field("abc").Resolve("def"))
                .AddMutationType<MutationWithOptionalArg>()
                .AddMutationConventions()
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething(input: { optional1: "something", optional2: null }) {
                            string
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "doSomething": {
                  "string": "something, null, unspecified"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task ExecuteRequestAsync_Should_ReportUnspecified_When_VariableIsOmitted()
    {
        // arrange
        var request = OperationRequestBuilder.New()
            .SetDocument(
                """
                mutation($a: String, $b: String) {
                    doSomething(input: { optional1: $a, optional2: $b }) {
                        string
                    }
                }
                """)
            .SetVariableValues("""{ "b": null }""")
            .Build();

        // act
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType(d => d.Field("abc").Resolve("def"))
                .AddMutationType<MutationWithOptionalArg>()
                .AddMutationConventions()
                .ExecuteRequestAsync(
                    request,
                    cancellationToken: TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "doSomething": {
                  "string": "unspecified, null, unspecified"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Mutation_With_ErrorWithInterface()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType(d => d.Field("abc").Resolve("def"))
                .AddMutationType<MutationWithInterfaces>()
                .AddType<IInterfaceError>()
                .AddType<IInterfaceError2>()
                .AddMutationConventions()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        result.ToString().MatchSnapshot();
    }

    [Fact]
    public async Task Mutation_With_ErrorAnnotatedAndCustomInterface()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType(d => d.Field("abc").Resolve("def"))
                .AddMutationType<MutationWithErrorInterface>()
                .AddErrorInterfaceType<IErrorInterface>()
                .AddType<IInterfaceError>()
                .AddType<IInterfaceError2>()
                .AddMutationConventions()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        result.ToString().MatchSnapshot();
    }

    [Fact]
    public async Task Mutation_With_MutationConventionsAndNamingConventions()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationConventionsAndNamingConventionsMutation>()
                .AddConvention<INamingConventions, CustomNamingConvention>()
                .AddMutationConventions()
                .ModifyOptions(o => o.StrictValidation = false)
                .ExecuteRequestAsync(
                    """
                    mutation {
                        doSomething_Named(input: { name_Named: "coco" }) {
                            user_Named {
                                id_Named
                                name_Named
                            }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "doSomething_Named": {
                  "user_Named": {
                    "id_Named": "00000000-0000-0000-0000-000000000000",
                    "name_Named": "coco"
                  }
                }
                }
            }
            """);
    }

    [Fact]
    public async Task MutationConvention_With_SnakeCase_ObjectField_NamingConvention_Uses_PascalCase_TypeNames()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<Issue4803Mutation>()
                .AddConvention<INamingConventions, Issue4803NamingConvention>()
                .AddMutationConventions(
                    new MutationConventionOptions { ApplyToAllMutations = true })
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();

        var schemaText = schema.ToString();

        Assert.Matches(
            @"type Issue4803Mutation \{[\s\S]*do_something\(input: DoSomethingInput!\): DoSomethingPayload!",
            schemaText);
        Assert.Contains("input DoSomethingInput {", schemaText);
        Assert.Contains("type DoSomethingPayload {", schemaText);
        Assert.Contains("issue4803_result: Issue4803Result", schemaText);
        Assert.Contains("user_name: String!", schemaText);
        Assert.DoesNotContain("Do_somethingInput", schemaText);
        Assert.DoesNotContain("Do_somethingPayload", schemaText);
        Assert.DoesNotContain("issue4803Result: Issue4803Result", schemaText);
        Assert.DoesNotContain("userName: String!", schemaText);
    }

    [Fact]
    public async Task MutationConvention_With_V15FieldNameFormat_Keeps_Underscores()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithV15FieldNameFormat>()
                .AddMutationConventions(
                    new MutationConventionOptions
                    {
                        ApplyToAllMutations = true,
                        InputTypeNamePattern = "{MutationName}InputType",
                        PayloadTypeNamePattern = "{MutationName}PayloadType"
                    })
                .ModifyOptions(o => o.StrictValidation = false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var schemaText = schema.ToString();

        // V15 style capitalizes the first letter but keeps the underscores intact.
        Assert.Contains("ch_myMutation(input: Ch_myMutationInputType!): Ch_myMutationPayloadType!", schemaText);
        Assert.Contains("input Ch_myMutationInputType {", schemaText);
        Assert.Contains("type Ch_myMutationPayloadType {", schemaText);
        Assert.DoesNotContain("ChMyMutationInputType", schemaText);
        Assert.DoesNotContain("ChMyMutationPayloadType", schemaText);
    }

    [Fact]
    public async Task Mutation_With_ErrorAnnotatedAndCustomInterface_LateAndEarlyRegistration()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType(d => d.Field("abc").Resolve("def"))
                .AddMutationType<MutationWithErrorInterface2>()
                .AddErrorInterfaceType<IErrorInterface>()
                .AddType<IInterfaceError>()
                .AddType<IInterfaceError2>()
                .AddMutationConventions()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        result.ToString().MatchSnapshot();
    }

    [Fact]
    public async Task InferErrorEvenIfExplicitFieldBindingIsUsed()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType(d => d.Field("abc").Resolve("def"))
                .AddMutationType<ExplicitMutation>(c => c.Field(t => t.DoSomething(0)))
                .AddMutationConventions()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.ToString().MatchSnapshot();
    }

    [Fact]
    public async Task MutationWithError_MutationConventionsNotEnabled_ThrowsSchemaException()
    {
        // arrange
        async Task Act() =>
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType<MutationWithUnionResult1>()
                .BuildSchemaAsync();

        // act & assert
        var exception =
            (SchemaException?)(await Assert.ThrowsAsync<SchemaException>(Act)).Errors[0].Exception;

        Assert.Equal(
            "Adding an error type `CustomException` to field `doSomething` failed as query or "
            + "mutation conventions were not enabled.",
            exception?.Errors[0].Message);
    }

    [Theory]
    [InlineData(typeof(MutationWithVoidResult))]
    [InlineData(typeof(MutationWithTaskResult))]
    [InlineData(typeof(MutationWithValueTaskResult))]
    public async Task Mutation_NotReturningValue_ThrowsSchemaException(Type mutationType)
    {
        // arrange
        async Task Act() =>
            await new ServiceCollection()
                .AddGraphQL()
                .AddMutationType(mutationType)
                .BuildSchemaAsync();

        // act & assert
        var exception = (SchemaException?)(await Assert.ThrowsAsync<SchemaException>(Act)).Errors[0].Exception;

        Assert.Equal(
            "The mutation field 'doSomething' must return a value.",
            exception?.Errors[0].Message);
    }

    public class ExplicitMutation
    {
        public FieldResult<int, ExplicitCustomError> DoSomething(int status)
            => new ExplicitCustomError { Message = "Error" };
    }

    public sealed class ExplicitCustomError
    {
        public required string Message { get; set; }
    }

    public class SimpleMutation
    {
        public string DoSomething(string something)
            => something;
    }

    public class SimpleMutationReturnList
    {
        public List<string> DoSomething(string something)
            => [something];
    }

    [ExtendObjectType("Mutation")]
    public class SimpleMutationExtension
    {
        public string DoSomething(string something)
            => something;
    }

    [ExtendObjectType("Mutation")]
    public class SimpleJsonMutationExtension
    {
        public string DoSomething(System.Text.Json.JsonElement something)
            => "Done";
    }

    public class SimpleMutationAttribute
    {
        [UseMutationConvention(
            InputTypeName = "InputTypeName",
            InputArgumentName = "inputArgumentName",
            PayloadTypeName = "PayloadTypeName",
            PayloadFieldName = "payloadFieldName")]
        public string DoSomething(string something)
        {
            throw new Exception();
        }
    }

    public class SimpleMutationAttributeOptOut
    {
        [UseMutationConvention(Disable = true)]
        public string DoSomething(string something)
        {
            throw new Exception();
        }
    }

    public class SimpleMutationPayloadOverride
    {
        public DoSomethingPayload DoSomething(string something)
        {
            throw new Exception();
        }
    }

    public class SimpleMutationPayloadOverrideWithError
    {
        [Error(typeof(CustomException))]
        public DoSomethingPayload DoSomething()
        {
            return new DoSomethingPayload();
        }
    }

    public class DoSomethingPayload
    {
        public string MyResult1 { get; set; } = null!;

        public string MyResult2 { get; set; } = null!;
    }

    internal sealed class SimpleMutation_ErrorViaTypeInterceptor : TypeInterceptor
    {
        public override void OnBeforeCompleteType(
            ITypeCompletionContext completionContext,
            TypeSystemConfiguration configuration)
        {
            if (configuration is not ObjectTypeConfiguration)
            {
                return;
            }
        }

        public override void OnBeforeRegisterDependencies(
            ITypeDiscoveryContext discoveryContext,
            TypeSystemConfiguration configuration)
        {
            if (configuration is ObjectTypeConfiguration objTypeDef)
            {
                foreach (var fieldDef in objTypeDef.Fields)
                {
                    if (fieldDef.Name != "doSomething")
                    {
                        continue;
                    }

                    foreach (var argDef in fieldDef.Arguments)
                    {
                        if (argDef.Name == "something")
                        {
                            fieldDef.AddErrorType(
                                discoveryContext.DescriptorContext,
                                typeof(OutOfMemoryException));
                        }
                    }
                }
            }
        }
    }

    public class SimpleMutationInputOverride
    {
        public string DoSomething(DoSomethingInput something)
        {
            throw new Exception();
        }
    }

    public class DoSomethingInput
    {
        public string MyInput1 { get; set; } = null!;

        public string MyInput2 { get; set; } = null!;
    }

    public class MutationWithIds
    {
        public User? DoSomething([ID("Foo")] Guid id)
        {
            return new User { Name = "Foo", Id = id };
        }
    }

    public class MutationWithIds2
    {
        public User? DoSomething([ID<Foo>] Guid id)
        {
            return new User { Name = "Foo", Id = id };
        }
    }

    public class Foo;

    public class MutationWithInputObject
    {
        public User? DoSomething(Test test)
        {
            return new User { Name = test.Name };
        }
    }

    public class Test
    {
        public string Name { get; set; } = null!;
    }

    public class MultipleArgumentMutation
    {
        public string DoSomething(string something1, string something2)
        {
            throw new Exception();
        }
    }

    public class MutationConventionsAndNamingConventionsMutation
    {
        public User DoSomething(string name)
        {
            return new User { Name = name };
        }
    }

    [PrefixMutationFields("ch_")]
    public class MutationWithV15FieldNameFormat
    {
        public string MyMutation(string value) => value;
    }

    public class SimpleMutationWithSingleError
    {
        [Error(typeof(CustomException))]
        public string DoSomething(string something)
            => throw new CustomException();
    }

    public class SimpleMutationWithTwoErrors
    {
        [Error(typeof(CustomException))]
        [Error(typeof(Custom2Exception))]
        public string DoSomething(string something)
            => throw new CustomException();
    }

    public class MutationWithUnionResult1
    {
        [Error(typeof(CustomException))]
        [Error(typeof(Custom2Exception))]
        public FieldResult<string> DoSomething(string something)
            => new(new Custom2Exception());
    }

    public class MutationWithUnionResult2
    {
        public FieldResult<string, Custom2Exception> DoSomething(string something)
            => new Custom2Exception();
    }

    [ExtendObjectType(OperationTypeNames.Mutation)]
    public class MutationWithUnionResult2_Task
    {
        public async Task<FieldResult<string, Custom2Exception>> DoSomething(string something)
            => await Task.FromResult(new Custom2Exception());
    }

    public class MutationWithUnionResult2_Success
    {
        public FieldResult<string, Custom2Exception> DoSomething(string something)
            => something;
    }

    public class MutationWithUnionResult3
    {
        public FieldResult<string, CustomException, Custom2Exception> DoSomething(
            string something)
            => new Custom2Exception();
    }

    public class MutationWithUnionResult3_Success
    {
        public FieldResult<string, CustomException, Custom2Exception> DoSomething(
            string something)
            => something;
    }

    public class MutationWithUnionResult4
    {
        public FieldResult<string, CustomException, Custom2Exception, Custom3Exception>
            DoSomething(string something)
            => new Custom2Exception();
    }

    public class MutationWithUnionResult4_Success
    {
        public FieldResult<string, CustomException, Custom2Exception, Custom3Exception>
            DoSomething(string something)
            => something;
    }

    public class MutationWithUnionResult5
    {
        public FieldResult<string, CustomException, Custom2Exception, Custom4Exception>
            DoSomething(string something)
            => new Custom4Exception();
    }

    public class MutationWithUnionResult5_Success
    {
        public FieldResult<string, CustomException, Custom2Exception, Custom4Exception>
            DoSomething(string something)
            => something;
    }

    public class MutationWithUnionResult6
    {
        public FieldResult<string, CustomException, Custom2Exception, Custom4Exception, Custom5>
            DoSomething(string something)
            => new Custom5();
    }

    public class MutationWithUnionResult6_Success
    {
        public FieldResult<string, CustomException, Custom2Exception, Custom4Exception, Custom5>
            DoSomething(string something)
            => something;
    }

    public class MutationWithUnionResult7
    {
        public FieldResult<string, CustomException, Custom2Exception, Custom4Exception, Custom5,
            Custom6> DoSomething(string something)
            => new Custom5();
    }

    public class MutationWithUnionResult7_Success
    {
        public FieldResult<string, CustomException, Custom2Exception, Custom4Exception, Custom5,
            Custom6> DoSomething(string something)
            => something;
    }

    public class CustomException : Exception
    {
        public override string Message => "Hello";
    }

    public class Custom2Exception : Exception
    {
        public override string Message => "Hello2";
    }

    public class Custom3Exception : Exception
    {
        public override string Message => "Hello3";
    }

    public class Custom4Exception : Exception
    {
        public override string Message => "Hello4";
    }

    public class Custom5
    {
        public string Message => "Hello5";
    }

    public class Custom6
    {
        public string Message => "Hello6";
    }

    public class Custom7
    {
        public Custom7(Custom6 c)
        {
            Message = c.Message;
        }

        public string Message { get; }
    }

    public class QueryWithMutationAnnotation
    {
        [UseMutationConvention]
        public string GetFoo() => "foo";
    }

    public class MutationWithInputPayload
    {
        public User? DoSomething(int userId)
        {
            return null;
        }
    }

    public class User
    {
        public Guid Id { get; set; }

        public string? Name { get; set; }
    }

    public class MutationWithErrorCollision
    {
        public FieldResult<string, FooError> Foo()
            => new FooError("some error");
    }

    public class FooError
    {
        public FooError(string message)
        {
            Message = message;
        }

        public string Message { get; }
    }

    public class MutationWithIListError
    {
        public FieldResult<string, ErrorWithCodes> DoSomething(int[] codes)
            => new ErrorWithCodes(codes);
    }

    public record ErrorWithCodes(IList<int> Codes)
    {
        public string Message => $"Codes {string.Join(", ", Codes)} not found.";
    }

    public class MutationWithPayloadOverride
    {
        [Error<CustomException>]
        [Error<Custom2Exception>]
        public DoSomething2Payload DoSomething2(int? userId)
            => userId.HasValue
                ? new DoSomething2Payload(userId)
                : throw new CustomException();
    }

    public class MutationAggregateError
    {
        [Error<CustomException>]
        public DoSomething2Payload DoSomething2(int? userId)
        {
            var errors = new List<Exception>
            {
                new CustomException(),
                new Custom2Exception()
            };

            throw new AggregateException(errors);
        }
    }

    public class SimpleMutationWithErrorObj
    {
        [Error<SomeNewError>]
        public string DoSomething(string something)
            => something;
    }

    public record DoSomething2Payload(int? UserId);

    public class ListReturnMutation
    {
        public FieldResult<List<ResultItem>> AddItem(AddItemInput input)
            => new List<ResultItem>
            {
                new(),
                new(),
                new()
            };

        public class AddItemInput
        {
            public int Count { get; set; }
        }

        public class ResultItem
        {
            public string Name { get; set; } = "Test";
        }
    }

    public record SomeNewError(string Message);

    public class CustomErrorConfig : MutationErrorConfiguration
    {
        public override void OnConfigure(
            IDescriptorContext context,
            ObjectFieldConfiguration mutationField)
        {
            mutationField.AddErrorType(context, typeof(SomeNewError));
            mutationField.MiddlewareConfigurations.Add(
                new(next => async ctx =>
                {
                    await next(ctx);
                    ctx.Result = new FieldError(new SomeNewError("This is my error."));
                }));
        }
    }

    public class MutationWithOptionalArg
    {
        public string DoSomething(
            Optional<string?> optional1,
            Optional<string?> optional2,
            Optional<string?> optional3)
            => string.Join(", ", optional1.ToString(), optional2.ToString(), optional3.ToString());
    }

    public class MutationWithInterfaces
    {
        [Error<ErrorWithInterface>]
        public bool DoSomething(string something) => true;
    }

    public class MutationWithErrorInterface
    {
        [Error<ErrorAnnotated>]
        [Error<ErrorAnnotatedAndNot>]
        public bool Annotated(string something) => true;
    }

    public class MutationWithErrorInterface2
    {
        [Error<ErrorAnnotated>]
        [Error<ErrorAnnotatedAndNot>]
        public bool Annotated(string something) => true;

        public ExampleResult ExampleResult(string something) => null!;
    }

    public class ExampleResult
    {
        public ErrorNotAnnotated NotAnnotated(string something) => null!;

        public ErrorAnnotatedAndNot Both(string something) => null!;
    }

    public class ErrorNotAnnotated : IErrorInterface
    {
        /// <inheritdoc />
        public string Message => string.Empty;
    }

    public class ErrorAnnotated : IErrorInterface, IInterfaceError
    {
        /// <inheritdoc />
        public string Message => string.Empty;

        /// <inheritdoc />
        public string Name => string.Empty;
    }

    public class ErrorAnnotatedAndNot : IErrorInterface, IInterfaceError2
    {
        /// <inheritdoc />
        public string Message => string.Empty;

        /// <inheritdoc />
        public string Name => string.Empty;
    }

    public interface IInterfaceError
    {
        string Name { get; }
    }

    public interface IInterfaceError2
    {
        string Name { get; }
    }

    public class ErrorWithInterface : IInterfaceError, IInterfaceError2
    {
        public string Name { get; set; } = null!;

        public string Message { get; set; } = null!;
    }

    public interface IErrorInterface
    {
        string Message { get; }
    }

    public class MutationWithVoidResult
    {
        [UseMutationConvention]
        public void DoSomething()
        {
        }
    }

    public class MutationWithTaskResult
    {
        [UseMutationConvention]
        public Task DoSomething() => Task.CompletedTask;
    }

    public class MutationWithValueTaskResult
    {
        [UseMutationConvention]
        public ValueTask DoSomething() => ValueTask.CompletedTask;
    }

    public class CustomNamingConvention : DefaultNamingConventions
    {
        public override string GetArgumentName(ParameterInfo parameter)
        {
            var name = base.GetArgumentName(parameter);
            return name + "_Named";
        }

        public override string GetArgumentDescription(ParameterInfo parameter)
        {
            return "GetArgumentDescription";
        }

        public override string GetMemberDescription(MemberInfo member, MemberKind kind)
        {
            return "GetMemberDescription";
        }

        public override string GetTypeName(Type type, TypeKind kind)
        {
            var name = base.GetTypeName(type, kind);
            return name + "_Named";
        }

        public override string GetEnumValueDescription(object value)
        {
            return "GetEnumValueDescription";
        }

        public override string GetMemberName(MemberInfo member, MemberKind kind)
        {
            var name = base.GetMemberName(member, kind);
            return name + "_Named";
        }

        public override string GetTypeDescription(Type type, TypeKind kind)
        {
            return "GetTypeDescription";
        }
    }

    public class Issue4803Mutation
    {
        public Issue4803Result DoSomething(string userName)
            => new() { UserName = userName };
    }

    public class Issue4803Result
    {
        public string UserName { get; set; } = null!;
    }

    public partial class Issue4803NamingConvention : DefaultNamingConventions
    {
        public override string GetMemberName(MemberInfo member, MemberKind kind)
        {
            if (kind is MemberKind.ObjectField or MemberKind.InputObjectField)
            {
                return ToSnakeCase(member.Name);
            }

            return base.GetMemberName(member, kind);
        }

        public override string GetMemberName(string originalMemberName, MemberKind kind)
        {
            if (kind is MemberKind.ObjectField or MemberKind.InputObjectField)
            {
                return ToSnakeCase(originalMemberName);
            }

            return base.GetMemberName(originalMemberName, kind);
        }

        private static string ToSnakeCase(string memberName)
        {
            var pattern = SnakeCasePatternRegex();
            return string.Join("_", pattern.Matches(memberName)).ToLowerInvariant();
        }

        [System.Text.RegularExpressions.GeneratedRegex(@"[A-Z]{2,}(?=[A-Z][a-z]+[0-9]*|\b)|[A-Z]?[a-z]+[0-9]*|[A-Z]|[0-9]+")]
        private static partial System.Text.RegularExpressions.Regex SnakeCasePatternRegex();
    }

    public sealed class PrefixMutationFieldsAttribute(string prefix) : ObjectTypeDescriptorAttribute
    {
        protected override void OnConfigure(
            IDescriptorContext context,
            IObjectTypeDescriptor descriptor,
            Type? type)
        {
            if (type is null)
            {
                return;
            }

            descriptor
                .Extend()
                .OnBeforeCreate((_, definition) =>
                {
                    foreach (var field in definition.Fields)
                    {
                        field.Name = prefix + field.Name;
                        field.UseV15MutationFieldNameFormat = true;
                    }
                });
        }
    }
}
