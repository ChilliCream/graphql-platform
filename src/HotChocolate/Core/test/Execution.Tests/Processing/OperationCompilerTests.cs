using System.Buffers;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using HotChocolate.Execution.Internal;
using HotChocolate.Language;
using HotChocolate.StarWars;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using EmptyServiceProvider = HotChocolate.Utilities.EmptyServiceProvider;

namespace HotChocolate.Execution.Processing;

public sealed class OperationCompilerTests
{
    [Fact]
    public void Prepare_One_Field()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                c => c
                    .Name("Query")
                    .Field("foo")
                    .Type<StringType>()
                    .Resolve("foo"))
            .Create();

        var document = Utf8GraphQLParser.Parse("{ foo }");

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Compile_Should_ExposeObjectSelectionSetThroughPublicContract()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                c => c
                    .Name("Query")
                    .Field("foo")
                    .Type<StringType>()
                    .Resolve("foo"))
            .Create();
        var document = Utf8GraphQLParser.Parse("{ foo }");

        // act
        var operation = OperationCompiler.Compile("opid", document, schema);
        ISelectionSet selectionSet = operation.RootSelectionSet;

        // assert
        Assert.Equal("Query", selectionSet.Type.Name);
        Assert.IsType<IObjectTypeDefinition>(selectionSet.Type, exactMatch: false);

        var selection = Assert.Single(selectionSet.GetSelections());
        Assert.Equal("Query", selection.DeclaringSelectionSet.Type.Name);
        Assert.IsType<IObjectTypeDefinition>(selection.DeclaringSelectionSet.Type, exactMatch: false);
    }

    [Fact]
    public void Prepare_Duplicate_Field()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                c => c
                    .Name("Query")
                    .Field("foo")
                    .Type<StringType>()
                    .Resolve("foo"))
            .Create();

        var document = Utf8GraphQLParser.Parse("{ foo foo }");

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    // The compiler preserves an empty root selection set in the compiled operation.
    [Fact]
    public void Compile_Should_CreateOperationWithEmptySelectionSet_When_RootSelectionSetIsEmpty()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                c => c
                    .Name("Query")
                    .Field("foo")
                    .Type<StringType>()
                    .Resolve("foo"))
            .Create();

        var document = Utf8GraphQLParser.Parse("{ }");

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Prepare_Inline_Fragment()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            {
                hero(episode: EMPIRE) {
                    name
                    ... on Droid {
                        primaryFunction
                    }
                    ... on Human {
                        homePlanet
                    }
                }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Prepare_Fragment_Definition()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            {
              hero(episode: EMPIRE) {
                  name
                  ... abc
                  ... def
              }
            }

            fragment abc on Droid {
                primaryFunction
            }

            fragment def on Human {
                homePlanet
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Nested_Fragments_with_Conditions()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            query ($if: Boolean!) {
                human(id: "1000") {
                    ... Human1 @include(if: $if)
                    ... Human2 @skip(if: $if)
                }
            }
            fragment Human1 on Human {
                friends {
                    edges {
                        ... FriendEdge1
                    }
                }
            }
            fragment FriendEdge1 on FriendsEdge {
                node {
                    __typename
                    friends {
                        nodes {
                            __typename
                            ... Human3
                        }
                    }
                }
            }
            fragment Human2 on Human {
                friends {
                    edges {
                        node {
                            __typename
                            ... Human3
                        }
                    }
                }
            }
            fragment Human3 on Human {
                name
                otherHuman {
                    __typename
                    name
                }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Prepare_Duplicate_Field_With_Skip()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                c => c
                    .Name("Query")
                    .Field("foo")
                    .Type<StringType>()
                    .Resolve("foo"))
            .Create();

        var document = Utf8GraphQLParser.Parse(
            "{ foo @skip(if: true) foo @skip(if: false) }");

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Field_Does_Not_Exist()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                c => c
                    .Name("Query")
                    .Field("foo")
                    .Type<StringType>()
                    .Resolve("foo"))
            .Create();

        var document = Utf8GraphQLParser.Parse("{ foo bar }");

        // act
        void Action()
        {
            OperationCompiler.Compile(
                "opid",
                document,
                schema);
        }

        // assert
        Assert.Equal(
            "Field `bar` does not exist on type `Query`.",
            Assert.Throws<GraphQLException>(Action).Message);
    }

    [Fact]
    public void Field_Is_Visible_When_One_Selection_Is_Visible_1()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            query foo($v: Boolean!){
                hero(episode: EMPIRE) {
                    name
                    ... abc @include(if: $v)
                }
            }

            fragment abc on Droid {
                name
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Field_Is_Visible_When_One_Selection_Is_Visible_2()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            query foo($v: Boolean!){
                hero(episode: EMPIRE) {
                    name @include(if: $v)
                    ... abc
                }
            }

            fragment abc on Droid {
                name
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Field_Is_Visible_When_One_Selection_Is_Visible_3()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            query foo($v: Boolean!, $q: Boolean!){
                hero(episode: EMPIRE) {
                    name @include(if: $v)
                    ... abc @include(if: $q)
                }
            }

            fragment abc on Droid {
                name
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Field_Is_Visible_When_One_Selection_Is_Visible_4()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            query foo($v: Boolean!){
                hero(episode: EMPIRE) {
                    name @include(if: $v)
                    ... abc
                }
            }

            fragment abc on Droid {
                name
                ... {
                    name
                }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Object_Field_Visibility_Is_Correctly_Inherited()
    {
        // arrange
        var vFalse = new Mock<IVariableValueCollection>();
        vFalse.Setup(t => t.GetValue<BooleanValueNode>(It.IsAny<string>())).Returns(BooleanValueNode.False);

        var vTrue = new Mock<IVariableValueCollection>();
        vTrue.Setup(t => t.GetValue<BooleanValueNode>(It.IsAny<string>())).Returns(BooleanValueNode.True);

        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            query foo($v: Boolean!) {
                hero(episode: EMPIRE) @include(if: $v) {
                    name
                }
                ... on Query {
                    hero(episode: EMPIRE) {
                        id
                    }
                }
                ... @include(if: $v) {
                    hero(episode: EMPIRE) {
                        height
                    }
                }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Nested_Fragments()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            query ($if: Boolean!) {
                human(id: "1000") {
                    ... Human1 @include(if: $if)
                    ... Human2 @skip(if: $if)
                }
            }
            fragment Human1 on Human {
                friends {
                    edges {
                        ... FriendEdge1
                    }
                }
            }
            fragment FriendEdge1 on FriendsEdge {
                node {
                    __typename
                    friends {
                        nodes {
                            __typename
                            ... Human3
                        }
                    }
                }
            }
            fragment Human2 on Human {
                friends {
                    edges {
                        node {
                            __typename
                            ... Human3
                        }
                    }
                }
            }
            fragment Human3 on Human {
                # This works
                name

                # This is returned as an empty object but should be populated
                otherHuman {
                    __typename
                    name
                }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Object_Field_Visibility_Is_Correctly_Inherited_2()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            query foo($v: Boolean!, $q: Boolean!) {
                hero(episode: EMPIRE) @include(if: $v) {
                    name @include(if: $q)
                }
                ... on Query {
                    hero(episode: EMPIRE) {
                        id
                    }
                }
                ... @include(if: $v) {
                    hero(episode: EMPIRE) {
                        height
                    }
                }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Object_Field_Visibility_Is_Correctly_Inherited_3()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            query foo($v: Boolean!, $q: Boolean!) {
              hero(episode: EMPIRE) @include(if: $v) {
                name @include(if: $q)
              }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Field_Based_Optimizers()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("root")
                    .Resolve(new Foo())
                    .UseOptimizer(new SimpleOptimizer()))
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            {
                root {
                    bar {
                        text
                    }
                }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Defer_Inline_Fragment()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            {
              hero(episode: EMPIRE) {
                name
                ... @defer {
                  id
                }
              }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Defer_Fragment_Spread()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            {
              hero(episode: EMPIRE) {
                name
                ... Foo @defer
              }
            }

            fragment Foo on Droid {
              id
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    // ------------------------------------------------------------------
    // Defer deduplication tests
    // Based on graphql-spec PR 1110 (incremental delivery) deduplication
    // semantics and the graphql-js reference implementation tests.
    // ------------------------------------------------------------------

    [Fact]
    public void Defer_Inline_Fragment_Deduplication_Non_Deferred_Wins()
    {
        // arrange
        // A field that appears both inside and outside @defer should NOT
        // be marked as deferred. The non-deferred usage wins per spec
        // GetFilteredDeferUsageSet: if any fieldDetails has no deferUsage,
        // the filtered set is cleared.
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            {
              hero(episode: EMPIRE) {
                name
                ... @defer {
                  name
                  id
                }
              }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Defer_Fragment_Spread_Deferred_And_Non_Deferred()
    {
        // arrange
        // Same named fragment used both with @defer and without.
        // Non-deferred usage wins regardless of order. Per spec,
        // if a fragment spread is visited without @defer first,
        // the name is added to visitedFragments and the deferred
        // spread is skipped. If deferred is first, the non-deferred
        // revisit overrides.
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            {
              hero(episode: EMPIRE) {
                ...CharFields @defer(label: "DeferCharFields")
                ...CharFields
              }
            }

            fragment CharFields on Character {
              name
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Defer_Fragment_Spread_Non_Deferred_Then_Deferred()
    {
        // arrange
        // Same fragment spread used non-deferred first, then deferred.
        // Non-deferred usage wins per spec.
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            {
              hero(episode: EMPIRE) {
                ...CharFields
                ...CharFields @defer(label: "DeferCharFields")
              }
            }

            fragment CharFields on Character {
              name
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Defer_Nested_Inline_Fragments()
    {
        // arrange
        // Two levels of nested @defer. Both fields should be deferred.
        // Per spec, nested defers create a parent chain of DeferUsages.
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            {
              hero(episode: EMPIRE) {
                ... @defer {
                  name
                  ... @defer {
                    id
                  }
                }
              }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Defer_Nested_Field_Overlap_Parent_And_Child()
    {
        // arrange
        // Field "name" appears in both parent and child @defer.
        // Per spec GetFilteredDeferUsageSet, when a deferUsage's
        // ancestor is also in the set, the child is removed.
        // The field is still deferred (delivered with the parent defer).
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            {
              hero(episode: EMPIRE) {
                ... @defer {
                  name
                  ... @defer {
                    name
                    id
                  }
                }
              }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Defer_Multiple_Nested_Same_Fragment()
    {
        // arrange
        // Multiple nested defers referencing the same fragment.
        // Demonstrates deduplication across multiple defer levels.
        // Per graphql-js test: "Can deduplicate multiple defers on
        // the same object"
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            {
              hero(episode: EMPIRE) {
                ... @defer {
                  ...CharFields
                  ... @defer {
                    ...CharFields
                    ... @defer {
                      ...CharFields
                    }
                  }
                }
              }
            }

            fragment CharFields on Character {
              name
              id
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Defer_If_False_Not_Deferred()
    {
        // arrange
        // @defer(if: false) should not produce deferred selections.
        // Per spec, when if argument is false, the defer directive
        // is ignored and no DeferUsage is created.
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            {
              hero(episode: EMPIRE) {
                ... @defer(if: false) {
                  name
                  id
                }
              }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        Assert.False(operation.HasIncrementalParts);
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Stream_With_Statically_True_Skip_Does_Not_Report_Incremental_Parts()
    {
        // arrange
        // @stream on a field that is itself statically excluded via @skip(if: true) never
        // reaches the compiled operation, so it must not be reported as incremental either.
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            {
              hero(episode: EMPIRE) {
                appearsIn @stream @skip(if: true)
              }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        Assert.False(operation.HasIncrementalParts);
    }

    [Fact]
    public void Stream_If_False_Does_Not_Report_Incremental_Parts()
    {
        // arrange
        // @stream(if: false) is a literal false if argument, so the field must not be
        // reported as incremental even though it is not statically excluded.
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            {
              hero(episode: EMPIRE) {
                appearsIn @stream(if: false)
              }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        Assert.False(operation.HasIncrementalParts);
    }

    [Fact]
    public void Defer_On_Statically_Skipped_Fragment_Does_Not_Report_Incremental_Parts()
    {
        // arrange
        // The fragment spread itself is statically excluded via @skip(if: true), so the
        // @defer nested inside its definition never reaches the compiled operation.
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            query Q {
              hero(episode: EMPIRE) {
                ...F @skip(if: true)
              }
            }

            fragment F on Character {
              ... @defer {
                name
              }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            "Q",
            document,
            schema);

        // assert
        Assert.False(operation.HasIncrementalParts);
    }

    [Fact]
    public async Task Compile_PreNormalized_Document_Reports_Incremental_Parts_Correctly()
    {
        // arrange
        // Both documents contain @defer, but only one carries the normalization marker.
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddStarWarsTypes()
            .AddStarWarsRepositories()
            .UseDefaultPipeline()
            .Services
            .BuildServiceProvider()
            .GetRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var operationCompiler = executor.Schema.Services.GetRequiredService<OperationCompiler>();

        var unmarkedDocument = Utf8GraphQLParser.Parse(
            """
            {
              hero(episode: EMPIRE) {
                ... @defer {
                  name
                }
              }
            }
            """);

        var unmarkedDefinition = (OperationDefinitionNode)unmarkedDocument.Definitions[0];
        var markedDefinition = unmarkedDefinition.WithDirectives(
            [.. unmarkedDefinition.Directives, new DirectiveNode(InternalDirectiveNames.HasIncrementalParts)]);
        var markedDocument = unmarkedDocument.WithDefinitions([markedDefinition]);

        // act
        var notIncremental = operationCompiler.Compile(
            "opid-1",
            "opid-1",
            operationName: null,
            unmarkedDocument,
            executor);

        var incremental = operationCompiler.Compile(
            "opid-2",
            "opid-2",
            operationName: null,
            markedDocument,
            executor);

        // assert
        Assert.False(notIncremental.HasIncrementalParts);
        Assert.True(incremental.HasIncrementalParts);
    }

    [Fact]
    public void Compile_TakesOnlyNormalizedDocuments_OnTheInstanceOverload()
    {
        // arrange
        var actualSignatures = typeof(OperationCompiler)
            .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.Name == nameof(OperationCompiler.Compile))
            .Select(DescribeSignature)
            .ToHashSet();

        var expectedSignatures = new HashSet<string>
        {
            "static(String, DocumentNode, Schema, IFeatureProvider)",
            "static(String, String, DocumentNode, Schema, IFeatureProvider)",
            "static(String, String, String, DocumentNode, Schema, IFeatureProvider)",

            "instance(String, String, String, DocumentNode, IFeatureProvider)"
        };

        // act & assert
        Assert.Equal(expectedSignatures, actualSignatures);
    }

    private static string DescribeSignature(MethodInfo method)
        => $"{(method.IsStatic ? "static" : "instance")}"
            + $"({string.Join(", ", method.GetParameters().Select(p => p.ParameterType.Name))})";

    [Fact]
    public async Task Defer_Different_Branches_Overlapping_Fields()
    {
        // arrange
        // Fields present in both the initial payload and a deferred
        // fragment. Only fields unique to the defer should be deferred.
        // Mirrors graphql-js test: "Deduplicates fields present in the
        // initial payload"
        var schema =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddDocumentFromString(
                    """
                    type Query {
                      foo: Foo
                    }

                    type Foo {
                      bar: Bar
                      baz: String
                    }

                    type Bar {
                      a: String
                      b: String
                    }
                    """)
                .UseField(next => next)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var document = Utf8GraphQLParser.Parse(
            """
            {
              foo {
                bar {
                  a
                }
                ... @defer {
                  bar {
                    b
                  }
                  baz
                }
              }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public async Task Defer_Different_Branches_Non_Overlapping_Levels()
    {
        // arrange
        // Two defers at different tree levels with overlapping field
        // paths. Mirrors graphql-js test: "Deduplicate fields with
        // deferred fragments in different branches at multiple
        // non-overlapping levels"
        var schema =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddDocumentFromString(
                    """
                    type Query {
                      a: A
                      g: G
                    }

                    type A {
                      b: B
                    }

                    type B {
                      c: C
                      e: E
                    }

                    type C {
                      d: String
                    }

                    type E {
                      f: String
                    }

                    type G {
                      h: String
                    }
                    """)
                .UseField(next => next)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var document = Utf8GraphQLParser.Parse(
            """
            {
              a {
                b {
                  c {
                    d
                  }
                  ... @defer {
                    e {
                      f
                    }
                  }
                }
              }
              ... @defer {
                a {
                  b {
                    e {
                      f
                    }
                  }
                }
                g {
                  h
                }
              }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public async Task Defer_Nested_With_Parent_Field_Deduplication()
    {
        // arrange
        // When a field appears in a parent @defer and also in a nested
        // child @defer, the field should only be delivered with the
        // parent defer. Mirrors graphql-js test: "Deduplicates fields
        // present in a parent defer payload"
        var schema =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddDocumentFromString(
                    """
                    type Query {
                      hero: Hero
                    }

                    type Hero {
                      nestedObject: NestedObject
                    }

                    type NestedObject {
                      deeperObject: DeeperObject
                    }

                    type DeeperObject {
                      foo: String
                      bar: String
                    }
                    """)
                .UseField(next => next)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var document = Utf8GraphQLParser.Parse(
            """
            {
              hero {
                ... @defer {
                  nestedObject {
                    deeperObject {
                      foo
                      ... @defer {
                        foo
                        bar
                      }
                    }
                  }
                }
              }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public async Task Defer_Multiple_Levels_Field_Deduplication()
    {
        // arrange
        // Deduplication across three levels: initial has foo, first
        // defer adds bar, second defer adds baz, third defer adds bak.
        // Mirrors graphql-js test: "Deduplicates fields with deferred
        // fragments at multiple levels"
        var schema =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddDocumentFromString(
                    """
                    type Query {
                      hero: Hero
                    }

                    type Hero {
                      nestedObject: NestedObject
                    }

                    type NestedObject {
                      deeperObject: DeeperObject
                    }

                    type DeeperObject {
                      foo: String
                      bar: String
                      baz: String
                      bak: String
                    }
                    """)
                .UseField(next => next)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var document = Utf8GraphQLParser.Parse(
            """
            {
              hero {
                nestedObject {
                  deeperObject {
                    foo
                  }
                }
                ... @defer {
                  nestedObject {
                    deeperObject {
                      foo
                      bar
                    }
                    ... @defer {
                      deeperObject {
                        foo
                        bar
                        baz
                        ... @defer {
                          foo
                          bar
                          baz
                          bak
                        }
                      }
                    }
                  }
                }
              }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public async Task Defer_Three_Fragments_Overlapping_Paths()
    {
        // arrange
        // Three top-level @defer fragment spreads on the same object type,
        // where two fragments select the same nested path (metrics.subgraphs.insights)
        // with different sub-selections. This mirrors a production query where
        // apiTopologyTileFragment and gatewaySubgraphsTileFragment both select
        // metrics.subgraphs.insights but with different fields per edge node.
        var schema =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddDocumentFromString(
                    """
                    type Query {
                      stage: Stage
                    }

                    type Stage {
                      id: ID!
                      displayName: String
                      essentials: Essentials
                      metrics: Metrics
                    }

                    type Essentials {
                      version: String
                    }

                    type Metrics {
                      operations: OperationMetrics
                      clients: ClientMetrics
                      subgraphs: SubgraphMetrics
                    }

                    type OperationMetrics {
                      summary: OperationSummary
                    }

                    type OperationSummary {
                      latency: Latency
                      throughput: Throughput
                    }

                    type Latency {
                      mean: Float
                    }

                    type Throughput {
                      opm: Float
                      errorRate: Float
                    }

                    type ClientMetrics {
                      insights: ClientInsightsConnection
                    }

                    type ClientInsightsConnection {
                      edges: [ClientInsightsEdge]
                    }

                    type ClientInsightsEdge {
                      node: ClientInsight
                    }

                    type ClientInsight {
                      id: ID!
                      name: String
                    }

                    type SubgraphMetrics {
                      insights: SubgraphInsightsConnection
                    }

                    type SubgraphInsightsConnection {
                      edges: [SubgraphInsightsEdge]
                      pageInfo: PageInfo
                    }

                    type SubgraphInsightsEdge {
                      node: SubgraphInsight
                      cursor: String
                    }

                    type SubgraphInsight {
                      id: ID!
                      name: String
                      impact: Float
                      latency: LatencyDataset
                      throughput: ThroughputDataset
                    }

                    type LatencyDataset {
                      dataset: [LatencyDataPoint]
                    }

                    type LatencyDataPoint {
                      epoch: Float
                      mean: Float
                    }

                    type ThroughputDataset {
                      dataset: [ThroughputDataPoint]
                    }

                    type ThroughputDataPoint {
                      epoch: Float
                      opm: Float
                      errorRate: Float
                    }

                    type PageInfo {
                      endCursor: String
                      hasNextPage: Boolean
                    }
                    """)
                .UseField(next => next)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var document = Utf8GraphQLParser.Parse(
            """
            query {
              stage {
                ...FragmentA @defer(label: "a")
                ...FragmentB @defer(label: "b")
                ...FragmentC @defer(label: "c")
                id
              }
            }

            fragment FragmentA on Stage {
              metrics {
                operations {
                  summary {
                    latency { mean }
                    throughput { opm errorRate }
                  }
                }
                clients {
                  insights {
                    edges {
                      node { id name }
                    }
                  }
                }
                subgraphs {
                  insights {
                    edges {
                      node { id name }
                    }
                  }
                }
              }
            }

            fragment FragmentB on Stage {
              displayName
              essentials { version }
            }

            fragment FragmentC on Stage {
              metrics {
                subgraphs {
                  insights {
                    edges {
                      node {
                        id
                        name
                        impact
                        latency { dataset { epoch mean } }
                        throughput { dataset { epoch opm errorRate } }
                      }
                      cursor
                    }
                    pageInfo { endCursor hasNextPage }
                  }
                }
              }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public void Reuse_Selection()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            """
            query Hero($episode: Episode, $withFriends: Boolean!) {
                hero(episode: $episode) {
                    name
                    friends @include(if: $withFriends) {
                        nodes {
                            id
                        }
                    }
                }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public async Task Large_Query_Test()
    {
        // arrange
        var schema =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddStarWarsTypes()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var document = Utf8GraphQLParser.Parse(
            FileResource.Open("LargeQuery.graphql"));

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public async Task Crypto_Details_Test()
    {
        // arrange
        var schema =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddDocumentFromString(FileResource.Open("Crypto.graphql"))
                .UseField(next => next)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var document = Utf8GraphQLParser.Parse(
            FileResource.Open("CryptoDetailQuery.graphql"));

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public async Task Crypto_Include()
    {
        // arrange
        var schema =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddDocumentFromString(FileResource.Open("Crypto.graphql"))
                .UseField(next => next)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var document = Utf8GraphQLParser.Parse(
            """
            query Crypto {
                assetBySymbol(symbol: "BTC") {
                    price {
                        lastPrice
                    }
                    ... PriceInfo @include(if: false)
                }
            }

            fragment PriceInfo on Asset {
              price {
                lastPrice
              }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public async Task Crypto_Fragment_Removes_Conditional_State_For_Price()
    {
        // arrange
        var schema =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddDocumentFromString(FileResource.Open("Crypto.graphql"))
                .UseField(next => next)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var document = Utf8GraphQLParser.Parse(
            """
            query Crypto {
                assetBySymbol(symbol: "BTC") {
                    price @include(if: false) {
                        lastPrice
                    }
                    ... PriceInfo
                }
            }

            fragment PriceInfo on Asset {
              price {
                lastPrice
              }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public async Task Crypto_Conditional_Fragment_Has_Additional_Field()
    {
        // arrange
        var schema =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddDocumentFromString(FileResource.Open("Crypto.graphql"))
                .UseField(next => next)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var document = Utf8GraphQLParser.Parse(
            """
            query Crypto {
                assetBySymbol(symbol: "BTC") {
                    price {
                        lastPrice
                    }
                    ... PriceInfo @include(if: false)
                }
            }

            fragment PriceInfo on Asset {
              price {
                lastPrice
                currency # this field should be conditional
              }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public async Task Crypto_List_Test()
    {
        // arrange
        var schema =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddDocumentFromString(FileResource.Open("Crypto.graphql"))
                .UseField(next => next)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var document = Utf8GraphQLParser.Parse(
            FileResource.Open("CryptoQuery.graphql"));

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public async Task AbstractTypes()
    {
        // arrange
        var schema =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddDocumentFromString(
                    """
                    type Query {
                      organizationUnits: [OrganizationUnit!]!
                    }

                    interface OrganizationUnit {
                      id: ID!
                      name: String!
                      someType: SomeType!
                      children: [OrganizationUnit!]!
                    }

                    type SomeType {
                        id: ID!
                        name: String!
                    }

                    type OrganizationUnit1 implements OrganizationUnit {
                      id: ID!
                      name: String!
                      someType: SomeType!
                      children: [OrganizationUnit!]!
                    }

                    type OrganizationUnit2 implements OrganizationUnit {
                      id: ID!
                      name: String!
                      someType: SomeType!
                      children: [OrganizationUnit!]!
                    }
                    """)
                .UseField(next => next)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var document = Utf8GraphQLParser.Parse(
            """
            {
                organizationUnits {
                    id
                    name
                    someType {
                        id
                        name
                    }
                    children {
                        id
                        name
                        someType {
                            id
                            name
                        }
                        children {
                            id
                            name
                            someType {
                                id
                                name
                            }
                        }
                    }
                }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public async Task Ensure_Selection_Backlog_Does_Not_Exponentially_Grow()
    {
        // arrange
        var schema =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddDocumentFromString(
                    """
                    type Query {
                      organizationUnits: [OrganizationUnit!]!
                    }

                    interface OrganizationUnit {
                      id: ID!
                      name: String!
                      someType: SomeType!
                      children: [OrganizationUnit!]!
                    }

                    type SomeType {
                        id: ID!
                        name: String!
                    }

                    type OrganizationUnit1 implements OrganizationUnit {
                      id: ID!
                      name: String!
                      someType: SomeType!
                      children: [OrganizationUnit!]!
                    }

                    type OrganizationUnit2 implements OrganizationUnit {
                      id: ID!
                      name: String!
                      someType: SomeType!
                      children: [OrganizationUnit!]!
                    }
                    """)
                .UseField(next => next)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var document = Utf8GraphQLParser.Parse(
            """
            {
                organizationUnits {
                    id
                    name
                    someType {
                        id
                        name
                    }
                    children {
                        id
                        name
                        someType {
                            id
                            name
                        }
                        children {
                            id
                            name
                            someType {
                                id
                                name
                            }
                        }
                    }
                }
            }
            """);

        // act
        OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        // Note: Metrics are no longer accessible with static method
    }

    [Fact]
    public async Task Resolve_Concrete_Types_From_Unions()
    {
        // arrange
        var schema =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<UnionQuery>()
                .AddType<TypeOne>()
                .AddType<TypeTwo>()
                .UseField(next => next)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var document = Utf8GraphQLParser.Parse(
            """
            query QueryName {
              oneOrTwo {
                ...TypeOneParts
                ...TypeTwoParts
              }
            }

            fragment TypeOneParts on TypeOne {
              field1 { name }
            }

            fragment TypeTwoParts on TypeTwo {
              field1 { name }
            }
            """);

        // act
        var operation = OperationCompiler.Compile(
            "opid",
            document,
            schema);

        // assert
        MatchSnapshot(document, operation);
    }

    [Fact]
    public async Task Resolve_Concrete_Types_From_Unions_Execute()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<UnionQuery>()
                .AddType<TypeOne>()
                .AddType<TypeTwo>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var document = Utf8GraphQLParser.Parse(
            """
            query QueryName {
              oneOrTwo {
                ...TypeOneParts
                ...TypeTwoParts
              }
            }

            fragment TypeOneParts on TypeOne {
              field1 { name }
            }

            fragment TypeTwoParts on TypeTwo {
              field1 { name }
            }
            """);

        // act
        var result = await executor.ExecuteAsync(
            builder => builder.SetDocument(document),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetSelectionById_Should_ReturnSelection_When_ElementStorageGrows(bool lazy)
    {
        // arrange
        var schema = await CreateFooBarSchemaAsync();
        var fields = string.Join(
            " ",
            Enumerable.Range(0, 160).Select(i => lazy ? $"f{i}: bar" : $"f{i}: __typename"));
        var document = Utf8GraphQLParser.Parse(lazy ? $"{{ foo {{ {fields} }} }}" : $"{{ {fields} }}");
        var operation = OperationCompiler.Compile("opid", document, schema);
        var rootSelection = operation.RootSelectionSet.Selections[0];

        // act
        var selections = lazy
            ? operation.GetSelectionSet(rootSelection).Selections
            : operation.RootSelectionSet.Selections;

        // assert
        Assert.Equal(160, selections.Length);
        Assert.Same(rootSelection, operation.GetSelectionById(rootSelection.Id));
        Assert.Same(selections[^1], operation.GetSelectionById(selections[^1].Id));
    }

    [Fact]
    public async Task GetSelectionSet_Should_KeepPreviousElementStorage_When_StorageGrows()
    {
        // arrange
        var schema = await CreateFooBarSchemaAsync();
        var fields = string.Join(" ", Enumerable.Range(0, 160).Select(i => $"f{i}: bar"));
        var document = Utf8GraphQLParser.Parse($"{{ foo {{ {fields} }} }}");
        var operation = OperationCompiler.Compile("opid", document, schema);
        var rootSelection = operation.RootSelectionSet.Selections[0];
        var previousStorage = GetElementsById(operation);

        // act
        operation.GetSelectionSet(rootSelection);
        OverwritePooledArray(previousStorage.Length);

        // assert
        Assert.NotSame(previousStorage, GetElementsById(operation));
        Assert.Same(rootSelection, previousStorage[rootSelection.Id]);
    }

    [Fact]
    public void GetSelectionSet_Should_CompileSelectionSet_When_PreviousCompilationFailed()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d =>
                {
                    d.Name("Query");
                    d.Field("failing").Resolve(new Foo()).UseOptimizer(new ThrowingOptimizer());
                    d.Field("foo").Resolve(new Foo());
                })
            .Create();
        var fields = string.Join(" ", Enumerable.Range(0, 300).Select(i => $"f{i}: bar {{ text }}"));
        var document = Utf8GraphQLParser.Parse($"{{ failing {{ {fields} }} foo {{ bar {{ text }} }} }}");
        var operation = OperationCompiler.Compile("opid", document, schema);
        var failing = operation.RootSelectionSet.Selections[0];
        var foo = operation.RootSelectionSet.Selections[1];

        // act
        var failure = Record.Exception(() => operation.GetSelectionSet(failing));
        var selectionSet = operation.GetSelectionSet(foo);

        // assert
        Assert.IsType<InvalidOperationException>(failure);
        var selection = Assert.Single(selectionSet.Selections.ToArray());
        Assert.Same(selection, operation.GetSelectionById(selection.Id));
    }

    [Fact]
    public void GetSelectionSet_Should_ReturnSelectionSetOfTypeContext_When_SelectionHasSeveralTypeContexts()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddDocumentFromString(
                """
                type Query {
                  hero: Character
                }

                interface Character {
                  name: String
                }

                type Human implements Character {
                  name: String
                  height: Float
                }

                type Droid implements Character {
                  name: String
                  primaryFunction: String
                }
                """)
            .Use(_ => _)
            .Create();
        var document = Utf8GraphQLParser.Parse(
            "{ hero { name ... on Human { height } ... on Droid { primaryFunction } } }");
        var operation = OperationCompiler.Compile("opid", document, schema);
        var hero = operation.RootSelectionSet.Selections[0];
        var human = schema.Types.GetType<ObjectType>("Human");
        var droid = schema.Types.GetType<ObjectType>("Droid");

        // act
        var first = operation.GetSelectionSet(hero, human);
        var second = operation.GetSelectionSet(hero, droid);
        var third = operation.GetSelectionSet(hero, human);
        var fourth = operation.GetSelectionSet(hero, droid);

        // assert
        Assert.Same(human, first.Type);
        Assert.Same(droid, second.Type);
        Assert.Same(first, third);
        Assert.Same(second, fourth);
    }

    [Fact]
    public async Task GetSelectionSet_Should_ReturnSelectionSetOfOperation_When_SelectionWasResolvedByAnotherOperation()
    {
        // arrange
        var schema = await CreateFooBarSchemaAsync();
        var document = Utf8GraphQLParser.Parse("{ foo { bar } }");
        var first = OperationCompiler.Compile("first", document, schema);
        var second = OperationCompiler.Compile("second", document, schema);
        var selection = first.RootSelectionSet.Selections[0];
        var resolvedByFirst = first.GetSelectionSet(selection);

        // act
        var resolvedBySecond = second.GetSelectionSet(selection);

        // assert
        Assert.Same(first, resolvedByFirst.DeclaringOperation);
        Assert.Same(second, resolvedBySecond.DeclaringOperation);
    }

    [Fact]
    public void Compile_Should_ReleasePreviousSchema_When_SchemaIsReplaced()
    {
        // arrange
        var previousSchema = CompileLargeOperationWithDiscardedSchema();
        var document = Utf8GraphQLParser.Parse("{ foo }");

        // act
        var operation = OperationCompiler.Compile("current", document, CreateFooSchema());
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        // assert
        Assert.False(previousSchema.IsAlive);
        GC.KeepAlive(operation);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CompileLargeOperationWithDiscardedSchema()
    {
        var schema = CreateFooSchema();
        var fields = string.Join(" ", Enumerable.Range(0, 160).Select(i => $"f{i}: foo"));
        var document = Utf8GraphQLParser.Parse($"{{ {fields} }}");
        OperationCompiler.Compile("previous", document, schema);
        return new WeakReference(schema);
    }

    private static void OverwritePooledArray(int length)
    {
        var array = ArrayPool<object>.Shared.Rent(length);
        Array.Fill(array, new object());
        ArrayPool<object>.Shared.Return(array, clearArray: true);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_elementsById")]
    private static extern ref object[] GetElementsById(Operation operation);

    private static async Task<Schema> CreateFooBarSchemaAsync()
        => await new ServiceCollection()
            .AddGraphQLServer()
            .AddDocumentFromString(
                """
                type Query {
                  foo: Foo
                }

                type Foo {
                  bar: String
                }
                """)
            .UseField(next => next)
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

    private static Schema CreateFooSchema()
        => SchemaBuilder.New()
            .AddServices(EmptyServiceProvider.Instance)
            .AddQueryType(
                c => c
                    .Name("Query")
                    .Field("foo")
                    .Type<StringType>()
                    .Resolve("foo"))
            .Create();

    [Fact]
    public async Task GetSelectionSet_Should_Throw_When_OperationHasTooManySelections()
    {
        // arrange
        var schema =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Foo>()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var document = Utf8GraphQLParser.Parse(CreateDocumentWithManySelections());
        var operation = OperationCompiler.Compile("opid", document, schema);

        // act
        void Action()
        {
            foreach (var selection in operation.RootSelectionSet.Selections)
            {
                operation.GetSelectionSet(selection);
            }
        }

        // assert
        var exception = Assert.Throws<GraphQLException>(Action);
        Assert.Equal(
            "The operation exceeds the maximum allowed number of selections and selection sets.",
            exception.Errors[0].Message);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ReturnError_When_OperationHasTooManySelections()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Foo>()
                // raise the selection limit so the operation reaches the compiler, which has its
                // own, higher limit that this test exercises.
                .ModifyValidationOptions(o => o.MaxAllowedSelections = int.MaxValue)
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            CreateDocumentWithManySelections(),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Contains(
            result.ExpectOperationResult().Errors,
            e => e.Message
                == "The operation exceeds the maximum allowed number of selections and selection sets.");
    }

    private static string CreateDocumentWithManySelections()
    {
        var sourceText = new StringBuilder("{");

        for (var i = 0; i < 200; i++)
        {
            sourceText.Append($" a{i}: bar {{ ...Fields }}");
        }

        sourceText.Append(" } fragment Fields on Bar {");

        for (var i = 0; i < 200; i++)
        {
            sourceText.Append($" f{i}: text");
        }

        return sourceText.Append(" }").ToString();
    }

    private static void MatchSnapshot(DocumentNode original, IOperation compiled)
    {
        var sb = new StringBuilder();
        sb.AppendLine(original.ToString());
        sb.AppendLine();
        sb.AppendLine("---------------------------------------------------------");
        sb.AppendLine();
        sb.AppendLine(compiled.ToString());
        sb.ToString().Replace("\r", "").MatchSnapshot();
    }

    public class Foo
    {
        public Bar Bar => new();
    }

    public class Bar
    {
        public string Text => "Bar";

        public Baz Baz => new();
    }

    public class Baz
    {
        public string Text => "Baz";
    }

    public class ThrowingOptimizer : ISelectionSetOptimizer
    {
        public void OptimizeSelectionSet(SelectionSetOptimizerContext context)
            => throw new InvalidOperationException();
    }

    public class SimpleOptimizer : ISelectionSetOptimizer
    {
        public void OptimizeSelectionSet(SelectionSetOptimizerContext context)
        {
            if (context.Path is { Name: "bar" })
            {
                var baz = context.TypeContext.Fields["baz"];
                var bazSelection = Utf8GraphQLParser.Syntax.ParseField("baz { text }");
                var bazPipeline = context.CompileResolverPipeline(baz, bazSelection);

                var compiledSelection = new Selection(
                    context.NewSelectionId(),
                    "someName",
                    SelectionPath.Root,
                    baz,
                    [new FieldSelectionNode(bazSelection, default(ConditionFlags))],
                    [],
                    isProjectionRequirement: false,
                    isInternal: true,
                    resolverPipeline: bazPipeline);

                context.AddSelection(compiledSelection);
            }
        }
    }

    public class UnionQuery
    {
        public IOneOrTwo OneOrTwo() => new TypeOne();
    }

    public class TypeOne : IOneOrTwo
    {
        public FieldOne1 Field1 => new();
    }

    public class TypeTwo : IOneOrTwo
    {
        public FieldTwo1 Field1 => new();
    }

    [UnionType]
    public interface IOneOrTwo;

    public class FieldOne1
    {
        public string Name => "Name";
    }

    public class FieldTwo1
    {
        public string Name => "Name";
    }
}
