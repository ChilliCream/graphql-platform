using Microsoft.Extensions.DependencyInjection;
using HotChocolate.Execution;
using HotChocolate.Language;
using HotChocolate.Tests;
using HotChocolate.Types;
using HotChocolate.Types.Descriptors;
using HotChocolate.Types.Descriptors.Configurations;

namespace HotChocolate;

public class SchemaFirstTests
{
    [Fact]
    public async Task DescriptionsAreCorrectlyRead()
    {
        // arrange
        var source = FileResource.Open("schema_with_multiline_descriptions.graphql");
        var query = FileResource.Open("IntrospectionQuery.graphql");

        // act & act
        await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(source)
            .ModifyOptions(o => o.SortFieldsByName = true)
            .UseField(next => next)
            .ExecuteRequestAsync(query, cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Interfaces_Impl_Interfaces_Are_Correctly_Exposed_Through_Introspection()
    {
        // arrange
        const string source = @"
                type Query {
                    c: C
                }

                interface A {
                    a: String
                }

                interface B implements A {
                    a: String
                }

                type C implements A & B {
                    a: String
                }
            ";
        var query = FileResource.Open("IntrospectionQuery.graphql");

        // act
        var schema = SchemaBuilder.New()
            .AddDocumentFromString(source)
            .Use(next => next)
            .ModifyOptions(o => o.StrictValidation = false)
            .Create();

        // assert
        var executor = schema.MakeExecutable();
        var result = await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);
        result.ToJson().MatchSnapshot();
    }

    [Fact]
    public async Task Execute_Against_Schema_With_Interface_Schema()
    {
        const string source = @"
                type Query {
                    pet: Pet
                }

                interface Pet {
                    name: String
                }

                type Cat implements Pet {
                    name: String
                }

                type Dog implements Pet {
                    name: String
                }
            ";

        await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(source)
            .AddResolver<PetQuery>("Query")
            .BindRuntimeType<Cat>()
            .BindRuntimeType<Dog>()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Execute_Against_Schema_With_Interface_Execute()
    {
        const string source = @"
                type Query {
                    pet: Pet
                }

                interface Pet {
                    name: String
                }

                type Cat implements Pet {
                    name: String
                }

                type Dog implements Pet {
                    name: String
                }
            ";

        await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(source)
            .AddResolver<PetQuery>("Query")
            .BindRuntimeType<Cat>()
            .BindRuntimeType<Dog>()
            .ExecuteRequestAsync(
                "{ pet { name __typename } }",
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task SchemaDescription()
    {
        // arrange
        const string sourceText = "\"\"\"\nMy Schema Description\n\"\"\""
            + "schema"
            + "{ query: Foo }"
            + "type Foo { bar: String }";

        // act
        var schema = SchemaBuilder.New()
            .AddDocumentFromString(sourceText)
            .Use(next => next)
            .Create();

        // assert
        var executor = schema.MakeExecutable();
        var result =
            await executor.ExecuteAsync(
                "{ __schema { description } }",
                TestContext.Current.CancellationToken);
        result.ToJson().MatchSnapshot();
    }

    [Fact]
    public async Task SchemaBuilder_BindType()
    {
        // arrange
        const string sourceText = "type Query { hello: String }";

        // act
        var schema = SchemaBuilder.New()
            .AddDocumentFromString(sourceText)
            .AddRootResolver(new { Query = new Query() })
            .Create();

        // assert
        var executor = schema.MakeExecutable();
        var result =
            await executor.ExecuteAsync("{ hello }", TestContext.Current.CancellationToken);
        result.ToJson().MatchSnapshot();
    }

    [Fact]
    public async Task SchemaBuilder_AddResolver()
    {
        // arrange
        const string sourceText = "type Query { hello: String }";

        // act
        var schema = SchemaBuilder.New()
            .AddDocumentFromString(sourceText)
            .AddResolver("Query", "hello", () => "World")
            .Create();

        // assert
        var executor = schema.MakeExecutable();
        var result =
            await executor.ExecuteAsync("{ hello }", TestContext.Current.CancellationToken);
        result.ToJson().MatchSnapshot();
    }

    [Fact]
    public void BuiltInScalarsAreRecognized()
    {
        // arrange
        const string sourceText = @"
                type Query {
                    string_field: String
                    string_non_null_field: String!
                    int_field: Int
                    int_non_null_field: Int!
                    float_field: Float
                    float_non_null_field: Float!
                    bool_field: Boolean
                    bool_non_null_field: Boolean!
                }";

        // act
        var schema = SchemaBuilder.New()
            .AddDocumentFromString(sourceText)
            .Use(_ => _)
            .Create();

        // assert
        schema.ToString().MatchSnapshot();
    }

    [Fact]
    public void BuiltInScalarsAreRecognized2()
    {
        // arrange
        const string sourceText = @"
                type Query {
                    foo: Foo
                }

                type Foo {
                    string_field: String
                    string_non_null_field: String!
                    int_field: Int
                    int_non_null_field: Int!
                    float_field: Float
                    float_non_null_field: Float!
                    bool_field: Boolean
                    bool_non_null_field: Boolean!
                }
            ";

        // act
        var schema = SchemaBuilder.New()
            .AddDocumentFromString(sourceText)
            .Use(_ => _)
            .Create();

        // assert
        schema.ToString().MatchSnapshot();
    }

    [Theory]
    [InlineData("Any")]
    [InlineData("Base64String")]
    [InlineData("Byte")]
    [InlineData("ByteArray")]
    [InlineData("Date")]
    [InlineData("DateTime")]
    [InlineData("Decimal")]
    [InlineData("Duration")]
    [InlineData("LocalDate")]
    [InlineData("LocalDateTime")]
    [InlineData("LocalTime")]
    [InlineData("Long")]
    [InlineData("Short")]
    [InlineData("UnsignedByte")]
    [InlineData("UnsignedInt")]
    [InlineData("UnsignedLong")]
    [InlineData("UnsignedShort")]
    [InlineData("URI")]
    [InlineData("URL")]
    [InlineData("UUID")]
    public void Create_Should_UseSchemaType_When_ObjectTypeIsNamedLikeBuiltInScalar(
        string typeName)
    {
        // arrange
        var sourceText =
            $$"""
            type Query {
                value: {{typeName}}
            }

            type {{typeName}} {
                amount: Int
            }
            """;

        // act
        var schema = SchemaBuilder.New()
            .AddDocumentFromString(sourceText)
            .Use(next => next)
            .Create();

        // assert
        var objectType = Assert.IsType<ObjectType>(schema.Types[typeName]);
        Assert.Same(objectType, schema.QueryType.Fields["value"].Type);
    }

    [Theory]
    [InlineData(
        "type Query { value: Duration } enum Duration { SHORT LONG }",
        TypeKind.Enum)]
    [InlineData(
        "type Query { value(arg: Duration): String } input Duration { amount: Int }",
        TypeKind.InputObject)]
    [InlineData(
        "type Query { value: Duration } interface Duration { amount: Int } "
        + "type Foo implements Duration { amount: Int }",
        TypeKind.Interface)]
    [InlineData(
        "type Query { value: Duration } union Duration = Foo type Foo { amount: Int }",
        TypeKind.Union)]
    public void Create_Should_UseSchemaType_When_NonObjectTypeIsNamedLikeBuiltInScalar(
        string sourceText,
        TypeKind kind)
    {
        // act
        var schema = SchemaBuilder.New()
            .AddDocumentFromString(sourceText)
            .Use(next => next)
            .Create();

        // assert
        Assert.Equal(kind, schema.Types["Duration"].Kind);
    }

    [Fact]
    public void Create_Should_ReportKindMismatch_When_ExtensionIsNamedLikeBuiltInScalar()
    {
        // arrange
        const string sourceText =
            """
            type Query {
                value: DateTime
            }

            extend type DateTime {
                amount: Int
            }
            """;

        // act
        static void Action() => SchemaBuilder.New()
            .AddDocumentFromString(sourceText)
            .Use(next => next)
            .Create();

        // assert
        var exception = Assert.Throws<SchemaException>(Action);
        var error = Assert.Single(exception.Errors);
        Assert.Equal(
            "The kind of the extension does not match the kind of the type `DateTime`.",
            error.Message);
    }

    [Fact]
    public async Task BuildSchemaAsync_Should_ReportDuplicateTypeName_When_SchemaTypeHasBoundName()
    {
        // arrange
        const string sourceText =
            """
            type Query {
                value: Duration
            }

            type Duration {
                amount: Int
            }
            """;

        // act
        static async Task Action() =>
            await new ServiceCollection()
                .AddGraphQL()
                .AddDocumentFromString(sourceText)
                .BindScalarType<DurationType>("Duration")
                .UseField(next => next)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        var exception = await Assert.ThrowsAsync<SchemaException>(Action);
        var error = Assert.Single(exception.Errors);
        Assert.Equal("The name `Duration` was already registered by another type.", error.Message);
        Assert.Equal("HC0065", error.Code);
    }

    [Fact]
    public void ListTypesAreRecognized()
    {
        // arrange
        const string sourceText = @"
                type Query {
                    foo: Foo
                }

                type Foo {
                    single_int: Int
                    list_int: [Int]
                    matrix_int: [[Int]]
                    nullable_single_int: Int!
                    nullable_list_int: [Int!]!
                    nullable_matrix_int: [[Int!]!]!
                }
            ";

        // act
        var schema = SchemaBuilder.New()
            .AddDocumentFromString(sourceText)
            .Use(_ => _)
            .Create();

        // assert
        schema.ToString().MatchSnapshot();
    }

    [Fact]
    public async Task SchemaBuilder_AnyType()
    {
        // arrange
        const string sourceText = "type Query { hello: Any }";

        // act
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(sourceText)
            .AddResolver<Query>()
            .AddJsonTypeConverter()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        var result = await executor.ExecuteAsync("{ hello }", TestContext.Current.CancellationToken);
        result.ToJson().MatchSnapshot();
    }

    [Fact]
    public async Task SchemaFirst_Cursor_Paging()
    {
        // arrange
        const string sdl = "type Query { items: [String!] }";

        // act
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddDocumentFromString(sdl)
                .BindRuntimeType<QueryWithItems>("Query")
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        schema.ToString().MatchSnapshot();
    }

    [Fact]
    public async Task SchemaFirst_Cursor_OffsetPaging()
    {
        // arrange
        const string sdl = "type Query { items: [String!] }";

        // act
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddDocumentFromString(sdl)
                .BindRuntimeType<QueryWithOffsetItems>("Query")
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        schema.ToString().MatchSnapshot();
    }

    [Fact]
    public async Task SchemaFirst_Cursor_Paging_With_Objects()
    {
        // arrange
        const string sdl = "type Query { items: [Person!] } type Person { name: String }";

        // act
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddDocumentFromString(sdl)
                .BindRuntimeType<QueryWithPersons>("Query")
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        schema.ToString().MatchSnapshot();
    }

    [Fact]
    public async Task SchemaFirst_Cursor_Paging_Execute()
    {
        // arrange
        const string sdl = "type Query { items: [String!] }";

        // act
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddDocumentFromString(sdl)
                .BindRuntimeType<QueryWithItems>("Query")
                .ExecuteRequestAsync("{ items { nodes } }", cancellationToken: TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task SchemaFirst_Cursor_Paging_With_Objects_Execute()
    {
        // arrange
        const string sdl = "type Query { items: [Person!] } type Person { name: String }";

        // act
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddDocumentFromString(sdl)
                .BindRuntimeType<QueryWithPersons>("Query")
                .ExecuteRequestAsync(
                    "{ items { nodes { name } } }",
                    cancellationToken: TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task SchemaFirst_Cursor_Paging_With_Resolver()
    {
        // arrange
        const string sdl = "type Query { items: [String!] }";

        // act
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddDocumentFromString(sdl)
                .AddResolver<QueryWithItems>("Query")
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        schema.ToString().MatchSnapshot();
    }

    [Fact]
    public async Task Reference_Schema_First_Types_From_Code_First_Models()
    {
        // arrange
        const string sdl = "type Person { name: String! }";

        // act
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddDocumentFromString(sdl)
                .AddQueryType<QueryCodeFirst>()
                .BindRuntimeType<Person>()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        schema.ToString().MatchSnapshot();
    }

    [Fact]
    public async Task Apply_Schema_Building_Directive()
    {
        // arrange
        const string sdl = "type Person { name: String! @desc(value: \"abc\") }";

        // act
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddDocumentFromString(sdl)
                .AddQueryType<QueryCodeFirst>()
                .BindRuntimeType<Person>()
                .ConfigureSchema(sb => sb.TryAddSchemaDirective(new CustomDescriptionDirective()))
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(
            "abc",
            schema.Types.GetType<ObjectType>("Person").Fields["name"].Description);
    }

    [Fact]
    public async Task Ensure_Input_Only_Enums_Are_Correctly_Bound()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(@"
                    type Query {
                        book(input: TestEnumInput): TestEnum
                    }

                    enum TestEnumInput { FOO_BAR_INPUT }
                    enum TestEnum { FOO_BAR }")
            .AddResolver<QueryEnumExample>("Query")
            .ExecuteRequestAsync(
                "{ book(input: FOO_BAR_INPUT) }",
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Ensure_Default_Values_With_Inputs_Are_Applied()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(
                """
                type Query {
                    book(input: Foo): String
                }

                input Foo { bar: String = "baz" }
                """)
            .AddResolver<QueryWithFooInput>("Query")
            .ModifyRequestOptions(o => o.IncludeExceptionDetails = true)
            .ExecuteRequestAsync(
                "{ book(input: { }) }",
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Ensure_Default_Values_With_Inputs_Can_Be_Overridden()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(
                """
                type Query {
                    book(input: Foo): String
                }

                input Foo { bar: String = "baz" }
                """)
            .AddResolver<QueryWithFooInput>("Query")
            .ExecuteRequestAsync(
                "{ book(input: { bar: \"baz123\" }) }",
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Ensure_Nested_Default_Values_Are_Applied_When_Argument_Default_Is_Used()
    {
        // arrange & act
        var result = await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(
                """
                type Query {
                    example(input: ExampleInput! = {}): Int!
                }

                input ExampleInput {
                    number: Int! = 3
                }
                """)
            .AddResolver<QueryWithExampleInput>("Query")
            .ExecuteRequestAsync(
                "{ example }",
                cancellationToken: TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "example": 3
              }
            }
            """);
    }

    [Fact]
    public async Task Ensure_Input_Only_Enums_Are_Correctly_Bound_When_Using_BindRuntimeType()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(@"
                    type Query {
                        book(input: TestEnumInput): TestEnum
                    }

                    enum TestEnumInput { FOO_BAR_INPUT }
                    enum TestEnum { FOO_BAR }")
            .BindRuntimeType<QueryEnumExample>("Query")
            .ExecuteRequestAsync(
                "{ book(input: FOO_BAR_INPUT) }",
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task SchemaFirst_DirectivesOnDirectiveDefinition_AreBound()
    {
        // arrange
        const string source =
            """
            type Query {
                field: String
            }

            directive @onDirectiveDefinition on DIRECTIVE_DEFINITION

            directive @custom @onDirectiveDefinition on OBJECT

            directive @old @deprecated(reason: "Use @custom.") on OBJECT
            """;

        // act
        var schema = await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(source)
            .ModifyOptions(o => o.RemoveUnusedTypeSystemDirectives = false)
            .UseField(next => next)
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        var custom = schema.DirectiveTypes["custom"];
        var old = schema.DirectiveTypes["old"];
        var directive = Assert.Single(custom.Directives);
        Assert.Equal("onDirectiveDefinition", directive.Name);
        Assert.True(old.IsDeprecated);
        Assert.Equal("Use @custom.", old.DeprecationReason);
    }

    [Fact]
    public void SchemaFirst_DirectiveOnDirectiveDefinitionWrongLocation_Errors()
    {
        // arrange
        const string source =
            """
            type Query {
                field: String
            }

            directive @onObject on OBJECT

            directive @custom @onObject on OBJECT
            """;

        // act
        static void Action() => SchemaBuilder.New()
            .AddDocumentFromString(source)
            .Use(next => next)
            .Create();

        // assert
        var exception = Assert.Throws<SchemaException>(Action);
        exception.Errors.Single().ToString().MatchSnapshot();
    }

    [Fact]
    public async Task SchemaFirst_DirectiveAppliedOnlyToDirectiveDefinition_SurvivesPruning()
    {
        // arrange
        // @custom is applied on Query so it survives pruning; @meta is applied
        // only to @custom's definition, so it must be kept alive transitively.
        const string source =
            """
            type Query @custom {
                field: String
            }

            directive @meta on DIRECTIVE_DEFINITION

            directive @custom @meta on OBJECT
            """;

        // act
        var schema = await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(source)
            .UseField(next => next)
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.True(schema.DirectiveTypes.ContainsName("meta"));
    }

    [Fact]
    public async Task SchemaFirst_DirectivesOnDirectiveDefinition_RoundTripInSdl()
    {
        // arrange
        // @custom and @old are applied to Query so they survive default
        // pruning; @onDirectiveDefinition survives transitively via @custom.
        const string source =
            """
            type Query @custom @old {
                field: String
            }

            directive @onDirectiveDefinition on DIRECTIVE_DEFINITION

            directive @custom @onDirectiveDefinition on OBJECT

            directive @old @deprecated(reason: "Use @custom.") on OBJECT
            """;

        // act
        var schema = await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(source)
            .UseField(next => next)
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public async Task DirectiveType_ToSyntaxNode_IncludesDirectivesAndDeprecated()
    {
        // arrange
        // @old is applied to Query so it survives default pruning.
        const string source =
            """
            type Query @old {
                field: String
            }

            directive @old @deprecated(reason: "Use @custom.") on OBJECT
            """;

        var schema = await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(source)
            .UseField(next => next)
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var sdl = schema.DirectiveTypes["old"].ToString();

        // assert
        sdl.MatchInlineSnapshot(
            """
            directive @old @deprecated(reason: "Use @custom.") on OBJECT
            """);
    }

    [Fact]
    public async Task SchemaFirst_ExtendDirective_MergesDirectivesIntoDefinition()
    {
        // arrange
        // @custom is applied on Query so it survives pruning; the directive
        // extensions add @onDirectiveDefinition and @deprecated to its definition.
        const string source =
            """
            type Query @custom {
                field: String
            }

            directive @onDirectiveDefinition on DIRECTIVE_DEFINITION

            directive @custom on OBJECT

            extend directive @custom @onDirectiveDefinition

            extend directive @custom @deprecated(reason: "Use something else.")
            """;

        // act
        var schema = await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(source)
            .UseField(next => next)
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        var custom = schema.DirectiveTypes["custom"];
        var directive = Assert.Single(custom.Directives);
        Assert.Equal("onDirectiveDefinition", directive.Name);
        Assert.True(custom.IsDeprecated);
        Assert.Equal("Use something else.", custom.DeprecationReason);
    }

    [Fact]
    public void SchemaFirst_ExtendDirectiveUnknownTarget_Errors()
    {
        // arrange
        const string source =
            """
            type Query {
                field: String
            }

            directive @onDirectiveDefinition on DIRECTIVE_DEFINITION

            extend directive @unknown @onDirectiveDefinition
            """;

        // act
        static void Action() => SchemaBuilder.New()
            .AddDocumentFromString(source)
            .Use(next => next)
            .Create();

        // assert
        var exception = Assert.Throws<SchemaException>(Action);
        exception.Errors.Single().ToString().MatchSnapshot();
    }

    [Fact]
    public void SchemaFirst_ExtendDirectiveNonRepeatableDuplicate_Errors()
    {
        // arrange
        const string source =
            """
            type Query {
                field: String
            }

            directive @onDirectiveDefinition on DIRECTIVE_DEFINITION

            directive @custom @onDirectiveDefinition on OBJECT

            extend directive @custom @onDirectiveDefinition
            """;

        // act
        static void Action() => SchemaBuilder.New()
            .AddDocumentFromString(source)
            .Use(next => next)
            .Create();

        // assert
        var exception = Assert.Throws<SchemaException>(Action);
        exception.Errors.Single().ToString().MatchSnapshot();
    }

    [Fact]
    public void SchemaFirst_DirectiveDefinitionSelfApplication_Errors()
    {
        // arrange
        const string source =
            """
            type Query {
                field: String
            }

            directive @custom @custom on DIRECTIVE_DEFINITION
            """;

        // act
        static void Action() => SchemaBuilder.New()
            .AddDocumentFromString(source)
            .Use(next => next)
            .Create();

        // assert
        var exception = Assert.Throws<SchemaException>(Action);
        exception.Errors.Single().ToString().MatchSnapshot();
    }

    [Fact]
    public void SchemaFirst_DirectiveDefinitionArgumentSelfApplication_Errors()
    {
        // arrange
        const string source =
            """
            type Query {
                field: String
            }

            directive @custom(arg: Int @custom) on ARGUMENT_DEFINITION | DIRECTIVE_DEFINITION
            """;

        // act
        static void Action() => SchemaBuilder.New()
            .AddDocumentFromString(source)
            .Use(next => next)
            .Create();

        // assert
        var exception = Assert.Throws<SchemaException>(Action);
        exception.Errors.Single().ToString().MatchSnapshot();
    }

    [Fact]
    public async Task SchemaFirst_ObjectTypeDeprecated_ReasonIsReadFromSdl()
    {
        // arrange
        const string sdl =
            """
            type Query { foo: Foo @deprecated(reason: "Use bar.") }

            type Foo @deprecated(reason: "Use Bar.") { id: ID }
            """;

        // act
        var schema = await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(sdl)
            .UseField(next => next)
            .ModifyOptions(o => o.EnableObjectDeprecation = true)
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("Use Bar.", schema.Types.GetType<ObjectType>("Foo").DeprecationReason);
    }

    [Fact]
    public async Task SchemaFirst_ExtendObjectTypeDeprecated_ReasonIsReadFromSdl()
    {
        // arrange
        const string sdl =
            """
            type Query { foo: Foo @deprecated(reason: "Use bar.") }

            type Foo { id: ID }

            extend type Foo @deprecated(reason: "Use Bar.")
            """;

        // act
        var schema = await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(sdl)
            .UseField(next => next)
            .ModifyOptions(o => o.EnableObjectDeprecation = true)
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("Use Bar.", schema.Types.GetType<ObjectType>("Foo").DeprecationReason);
    }

    [Fact]
    public async Task SchemaFirst_ObjectTypeDeprecated_IsIgnoredWhenOptionIsDisabled()
    {
        // arrange
        const string sdl =
            """
            type Query { foo: Foo }

            type Foo @deprecated(reason: "Use Bar.") { id: ID }
            """;

        // act
        var schema = await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(sdl)
            .UseField(next => next)
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        var fooType = schema.Types.GetType<ObjectType>("Foo");
        Assert.False(fooType.IsDeprecated);
        Assert.Null(fooType.DeprecationReason);
    }

    public class Query
    {
        public string Hello() => "World";
    }

    public class QueryWithItems
    {
        [UsePaging]
        public string[] GetItems() => ["a", "b"];
    }

    public class QueryWithOffsetItems
    {
        [UseOffsetPaging]
        public string[] GetItems() => ["a", "b"];
    }

    public class QueryWithPersons
    {
        [UsePaging]
        public Person[] GetItems() => [new Person { Name = "Foo" }];
    }

    public class QueryWithOffsetPersons
    {
        [UseOffsetPaging]
        public Person[] GetItems() => [new Person { Name = "Foo" }];
    }

    public class QueryCodeFirst
    {
        [GraphQLType("Person!")]
        public object GetPerson() => new Person { Name = "Hello" };
    }

    public class Person
    {
        public required string Name { get; set; }
    }

    public class CustomDescriptionDirective : ISchemaDirective
    {
        public string Name => "desc";

        public void ApplyConfiguration(
            IDescriptorContext context,
            DirectiveNode directiveNode,
            ITypeSystemConfiguration definition,
            Stack<ITypeSystemConfiguration> path)
        {
            if (definition is ObjectFieldConfiguration objectField)
            {
                objectField.Description = (string?)directiveNode.Arguments.First().Value.Value;
            }
        }
    }

    public class PetQuery
    {
        public IPet GetPet() => new Cat("Mauzi");
    }

    public interface IPet
    {
        string Name { get; }
    }

    public class Cat(string name) : IPet
    {
        public string Name { get; } = name;
    }

    public class Dog(string name) : IPet
    {
        public string Name { get; } = name;
    }
}

public class QueryEnumExample
{
    public TestEnum GetBook(TestEnumInput input)
    {
        return TestEnum.FooBar;
    }
}

public enum TestEnum
{
    FooBar
}

public enum TestEnumInput
{
    FooBarInput
}

public class QueryWithFooInput
{
    public string GetBook(Foo input) => input.Bar;
}

public class Foo(string bar)
{
    public string Bar { get; } = bar;
}

public class QueryWithExampleInput
{
    public int GetExample(ExampleInput input) => input.Number;
}

public class ExampleInput(int number)
{
    public int Number { get; } = number;
}
