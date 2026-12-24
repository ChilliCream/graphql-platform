using Microsoft.Extensions.DependencyInjection;
using HotChocolate.Configuration;
using HotChocolate.Types;

namespace HotChocolate.Execution;

public sealed class IntrospectionTests
{
    [Fact]
    public async Task TypeNameIntrospectionOnQuery()
    {
        // arrange
        const string query = "{ __typename }";
        var executor = CreateSchema().MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task TypeNameIntrospectionNotOnQuery()
    {
        // arrange
        const string query = "{ b { __typename } }";
        var executor = CreateSchema().MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Query_Specified_By()
    {
        // arrange
        const string query = "{ __type (name: \"DateTime\") { specifiedByURL } }";

        var executor =
            SchemaBuilder.New()
                .AddQueryType(d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<DateTimeType>()
                    .Resolve(default(DateTime)))
                .Create()
                .MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task TypeIntrospectionOnQuery()
    {
        // arrange
        const string query = "{ __type (name: \"Foo\") { name } }";
        var executor = CreateSchema().MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task TypeIntrospectionOnQueryWithFields()
    {
        // arrange
        const string query =
            "{ __type (name: \"Foo\") "
            + "{ name fields { name type { name } } } }";
        var executor = CreateSchema().MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task ExecuteGraphiQLIntrospectionQuery()
    {
        // arrange
        var query = FileResource.Open("IntrospectionQuery.graphql");
        var executor = CreateSchema().MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task ExecuteGraphiQLIntrospectionQuery_ToJson()
    {
        // arrange
        var query = FileResource.Open("IntrospectionQuery.graphql");
        var executor = CreateSchema().MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        result.ToJson().MatchSnapshot();
    }

    [Fact]
    public async Task FieldMiddlewareDoesNotHaveAnEffectOnIntrospection()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType<Query>()
            .Use(next => async context =>
            {
                await next.Invoke(context);

                if (context.Result is string s)
                {
                    context.Result = s.ToUpperInvariant();
                }
            })
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(
            "{ __typename a }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task FieldMiddlewareHasAnEffectOnIntrospectIfSwitchedOn()
    {
        // arrange
        const string query = "{ __typename a }";

        var schema = SchemaBuilder.New()
            .AddQueryType<Query>()
            .Use(next => async context =>
            {
                await next.Invoke(context);

                if (context.Result is string s)
                {
                    context.Result = s.ToUpperInvariant();
                }
            })
            .ModifyOptions(o =>
                o.FieldMiddleware = FieldMiddlewareApplication.AllFields)
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task DirectiveMiddlewareDoesWorkOnIntrospection()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType<Query>()
            .AddDirectiveType<UpperDirectiveType>()
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(
            "{ __typename @upper a }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task DefaultValueIsInputObject()
    {
        // arrange
        var query = FileResource.Open("IntrospectionQuery.graphql");
        var executor = SchemaBuilder.New()
            .AddQueryType<BarType>()
            .ModifyOptions(o => o.RemoveUnreachableTypes = false)
            .Create()
            .MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task DirectiveIntrospection_AllDirectives_Public()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddDocumentFromString(
                    """
                    type Query {
                        foo: String
                            @foo
                            @bar(baz: "ABC")
                            @bar(baz: null)
                            @bar(quox: { a: "ABC" })
                            @bar(quox: { a: "DEF" })
                            @bar
                    }

                    input SomeInput {
                        a: String!
                    }

                    directive @foo on FIELD_DEFINITION

                    directive @bar(baz: String, quox: SomeInput) repeatable on FIELD_DEFINITION
                    """)
                .UseField(next => next)
                .ModifyOptions(o => o.EnableDirectiveIntrospection = true)
                .ExecuteRequestAsync(
                    """
                    {
                        __schema {
                            types {
                                fields {
                                    appliedDirectives {
                                        name
                                        args {
                                            name
                                            value
                                        }
                                    }
                                }
                            }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task DirectiveIntrospection_AllDirectives_Internal()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddDocumentFromString(
                    """
                    type Query {
                        foo: String
                            @foo
                            @bar(baz: "ABC")
                            @bar(baz: null)
                            @bar(quox: { a: "ABC" })
                            @bar(quox: { a: "DEF" })
                            @bar
                    }

                    input SomeInput {
                        a: String!
                    }

                    directive @foo on FIELD_DEFINITION

                    directive @bar(baz: String, quox: SomeInput) repeatable on FIELD_DEFINITION
                    """)
                .UseField(next => next)
                .ModifyOptions(o => o.EnableDirectiveIntrospection = true)
                .ModifyOptions(o => o.DefaultDirectiveVisibility = DirectiveVisibility.Internal)
                .ExecuteRequestAsync(
                    """
                    {
                        __schema {
                            types {
                                fields {
                                    appliedDirectives {
                                        name
                                        args {
                                            name
                                            value
                                        }
                                    }
                                }
                            }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task DirectiveIntrospection_SomeDirectives_Internal()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddDocumentFromString(
                    """
                    type Query {
                        foo: String
                            @foo
                            @bar(baz: "ABC")
                            @bar(baz: null)
                            @bar(quox: { a: "ABC" })
                            @bar(quox: { a: "DEF" })
                            @bar
                    }

                    input SomeInput {
                        a: String!
                    }

                    directive @bar(baz: String, quox: SomeInput) repeatable on FIELD_DEFINITION
                    """)
                .UseField(next => next)
                .ModifyOptions(o => o.EnableDirectiveIntrospection = true)
                .AddDirectiveType(d =>
                {
                    d.Name("foo");
                    d.Location(DirectiveLocation.FieldDefinition);
                    d.Internal();
                })
                .ExecuteRequestAsync(
                    """
                    {
                        __schema {
                            types {
                                fields {
                                    appliedDirectives {
                                        name
                                        args {
                                            name
                                            value
                                        }
                                    }
                                }
                            }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task DirectiveIntrospection_AllDirectives_Public_When_DisableInternalDirectives_Is_True()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQL()
                .AddDocumentFromString(
                    """
                    type Query {
                        foo: String
                            @foo
                            @bar(baz: "ABC")
                            @bar(baz: null)
                            @bar(quox: { a: "ABC" })
                            @bar(quox: { a: "DEF" })
                            @bar
                    }

                    input SomeInput {
                        a: String!
                    }

                    directive @bar(baz: String, quox: SomeInput) repeatable on FIELD_DEFINITION
                    """)
                .UseField(next => next)
                .ModifyOptions(o => o.EnableDirectiveIntrospection = true)
                .ModifyOptions(o => o.DefaultDirectiveVisibility = DirectiveVisibility.Internal)
                .ModifyOptions(o => o.DisableInternalDirectives = true)
                .AddDirectiveType(d =>
                {
                    d.Name("foo");
                    d.Location(DirectiveLocation.FieldDefinition);
                    d.Internal();
                })
                .ExecuteRequestAsync(
                    """
                    {
                        __schema {
                            types {
                                fields {
                                    appliedDirectives {
                                        name
                                        args {
                                            name
                                            value
                                        }
                                    }
                                }
                            }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchSnapshot();
    }

    [Fact]
    public async Task DirectiveDeprecationIsExposed()
    {
        // arrange
        const string query =
            """
            {
                __schema {
                    directives {
                        name
                        isDeprecated
                        deprecationReason
                    }
                }
            }
            """;

        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(
                """
                type Query @current {
                    field: String
                }

                directive @current on OBJECT
                """)
            .UseField(next => next)
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task DeprecatedDirectivesAreFilteredByDefault()
    {
        // arrange
        const string query =
            """
            {
                defaultDirectives: __schema {
                    directives {
                        name
                    }
                }
                allDirectives: __schema {
                    directives(includeDeprecated: true) {
                        name
                        deprecationReason
                    }
                }
            }
            """;

        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(
                """
                type Query @old @current {
                    field: String
                }

                directive @old @deprecated(reason: "Use @current.") on OBJECT

                directive @current on OBJECT
                """)
            .UseField(next => next)
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        // @old must only appear in the allDirectives list.
        result.MatchSnapshot();
    }

    [Fact]
    public async Task DirectiveDefinitionLocationIsExposed()
    {
        // arrange
        const string query =
            """
            {
                __type(name: "__DirectiveLocation") {
                    enumValues {
                        name
                    }
                }
                __schema {
                    directives {
                        name
                        locations
                    }
                }
            }
            """;

        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(
                """
                type Query {
                    field: String
                }

                directive @onDirectiveDefinition on DIRECTIVE_DEFINITION
                """)
            .UseField(next => next)
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task AppliedDirectivesOnDirectiveDefinitionAreExposed()
    {
        // arrange
        const string query =
            """
            {
                __schema {
                    directives {
                        name
                        appliedDirectives {
                            name
                            args {
                                name
                                value
                            }
                        }
                    }
                }
            }
            """;

        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(
                """
                type Query {
                    field: String
                }

                directive @meta(name: String!) on DIRECTIVE_DEFINITION

                directive @annotated @meta(name: "example") on FIELD
                """)
            .UseField(next => next)
            .ModifyOptions(o => o.EnableDirectiveIntrospection = true)
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(query, TestContext.Current.CancellationToken);

        // assert
        // @annotated carries the applied @meta directive.
        result.MatchSnapshot();
    }

    private static Schema CreateSchema()
    {
        return SchemaBuilder.New()
            .AddType<BarDirectiveType>()
            .AddQueryType<Query>()
            .ModifyOptions(o => o.RemoveUnreachableTypes = false)
            .Create();
    }

    private sealed class Query : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor descriptor)
        {
            descriptor.Name("Query");

            descriptor.Field("a")
                .Type<StringType>()
                .Resolve(() => "a");

            descriptor.Field("b")
                .Type<Foo>()
                .Resolve(() => new object());

            descriptor.Field("c")
                .Type<StringType>()
                .Argument("c_arg", x => x.Type<StringType>().Deprecated("TEST"))
                .Resolve(() => "c");

            descriptor.Field("d")
                .Type<StringType>()
                .Argument("d_arg", x => x.Type<FooInput>())
                .Resolve(() => "d");
        }
    }

    private sealed class BarDirectiveType : DirectiveType
    {
        protected override void Configure(IDirectiveTypeDescriptor descriptor)
        {
            descriptor.Name("Bar");
            descriptor.Location(DirectiveLocation.Query | DirectiveLocation.Field);
            descriptor.Argument("a").Type<StringType>();
            descriptor.Argument("b").Type<StringType>().Deprecated("TEST 3");
        }
    }

    private sealed class FooInput : InputObjectType
    {
        protected override void Configure(IInputObjectTypeDescriptor descriptor)
        {
            descriptor.Name("FooInput");

            descriptor.Field("a").Type<StringType>();

            descriptor.Field("b").Type<StringType>().Deprecated("TEST 2");
        }
    }

    private sealed class Foo : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor descriptor)
        {
            descriptor.Name("Foo");

            descriptor.Field("a")
                .Type<StringType>()
                .Resolve(() => "foo.a");
        }
    }

    private sealed class BarType : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor descriptor)
        {
            descriptor.Name("Bar");
            descriptor.Field("a")
                .Type<StringType>()
                .Argument("b",
                    a => a.Type<BazType>()
                        .DefaultValue(new Baz(qux: "fooBar")))
                .Resolve(() => "foo.a");
        }
    }

    public class BazType : InputObjectType<Baz>
    {
        protected override void Configure(IInputObjectTypeDescriptor<Baz> descriptor)
        {
            descriptor.Name("Baz");
            descriptor.Field(t => t.Qux).DefaultValue("123456");
        }
    }

    public class Baz(string qux)
    {
        public string Qux { get; set; } = qux;
    }

    private sealed class UpperDirectiveType : DirectiveType
    {
        protected override void Configure(IDirectiveTypeDescriptor descriptor)
        {
            descriptor.Name("upper");
            descriptor.Location(DirectiveLocation.Field);
            descriptor.Use((next, _) => async context =>
            {
                await next.Invoke(context);

                if (context.Result is string s)
                {
                    context.Result = s.ToUpperInvariant();
                }
            });
        }
    }
}
