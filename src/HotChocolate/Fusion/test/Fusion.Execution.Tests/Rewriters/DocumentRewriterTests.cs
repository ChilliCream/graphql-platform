using System.Collections;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Language.Visitors;

namespace HotChocolate.Fusion.Execution.Rewriters;

public sealed class DocumentRewriterTests : FusionTestBase
{
    [Fact]
    public void Inline_Into_ProductById_SelectionSet()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    ... Product
                }
            }

            fragment Product on Product {
                id
                name
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productById(id: 1) {
                id
                name
              }
            }
            """);
    }

    [Fact]
    public void Inline_Into_ProductById_SelectionSet_2_Levels()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    ... Product1
                }
            }

            fragment Product1 on Product {
                ... Product2
            }

            fragment Product2 on Product {
                id
                name
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productById(id: 1) {
                id
                name
              }
            }
            """);
    }

    [Fact]
    public void Inline_Inline_Fragment_Into_ProductById_SelectionSet_1()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    ... {
                        id
                        name
                    }
                }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productById(id: 1) {
                id
                name
              }
            }
            """);
    }

    [Fact]
    public void Inline_Into_ProductById_SelectionSet_3_Levels()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    ... on Product {
                        ... Product1
                    }
                }
            }

            fragment Product1 on Product {
                ... Product2
            }

            fragment Product2 on Product {
                id
                name
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productById(id: 1) {
                id
                name
              }
            }
            """);
    }

    [Fact]
    public void Always_Included_Selections_Are_Inlined()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    id
                    ... @include(if: true) {
                        id
                        name
                    }
                }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productById(id: 1) {
                id
                name
              }
            }
            """);
    }

    [Fact]
    public void Remove_Statically_Excluded_Fragment()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    id
                    ... @include(if: false) {
                        id
                        name
                    }
                }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition, true);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productById(id: 1) {
                id
              }
            }
            """);
    }

    [Fact]
    public void Deduplicate_Fields()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    ... Product
                    name
                }
            }

            fragment Product on Product {
                id
                name
                name
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productById(id: 1) {
                id
                name
              }
            }
            """);
    }

    [Fact]
    public void Remove_Statically_Included_Fragment_Spread()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    ... Product @skip(if: true)
                    name
                }
            }

            fragment Product on Product {
                id
                name
                name
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition, true);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productById(id: 1) {
                name
              }
            }
            """);
    }

    [Fact]
    public void Remove_Statically_Excluded_Field()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    id
                    ... {
                        id
                        name @include(if: false)
                    }
                }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition, true);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productById(id: 1) {
                id
              }
            }
            """);
    }

    [Fact]
    public void Remove_Statically_Excluded_Field_2()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    id @include(if: false)
                }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition, true);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productById(id: 1) {
                __typename @fusion__empty
              }
            }
            """);
    }

    [Fact]
    public void Field_With_Empty_SelectionSet_Selects_TypeName()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) { }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productById(id: 1) {
                __typename @fusion__empty
              }
            }
            """);
    }

    [Fact]
    public void InlineFragment_With_Empty_SelectionSet_Selects_TypeName()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              media: Media
            }

            interface Media {
              id: ID!
            }

            type Book implements Media {
              id: ID!
              title: String!
            }

            type Movie implements Media {
              id: ID!
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                media {
                    ... on Book { }
                }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              media {
                ... on Book {
                  __typename @fusion__empty
                }
              }
            }
            """);
    }

    [Fact]
    public void Field_With_Selections_Excluded_By_Its_Own_Condition_Selects_TypeName()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
                productById(id: 1) @skip(if: $skip) {
                    id @include(if: $skip)
                }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productById(id: 1) @skip(if: $skip) {
                __typename @fusion__empty
              }
            }
            """);
    }

    [Fact]
    public void Mutation_Field_With_Empty_SelectionSet_Selects_TypeName()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              productById(id: ID!): Product
            }

            type Mutation {
              createProduct(name: String!): Product
            }

            type Product {
              id: ID!
              name: String!
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            mutation {
                createProduct(name: "Table") { }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            mutation {
              createProduct(name: "Table") {
                __typename @fusion__empty
              }
            }
            """);
    }

    [Fact]
    public void Remove_Statically_Included_Skip_Included()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
                productById(id: 1) {
                    id @skip(if: $skip) @include(if: true)
                    name @include(if: false)
                    description @include(if: true)
                    description @skip(if: false)
                }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition, true);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productById(id: 1) {
                description
                id @skip(if: $skip)
              }
            }
            """);
    }

    [Fact]
    public void Leafs_With_Different_Directives_Do_Not_Merge()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
                productById(id: 1) {
                    ... Product
                }
            }

            fragment Product on Product {
                id
                name @include(if: $skip)
                name @include(if: $skip)
                name @skip(if: $skip)
                name @skip(if: $skip)
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productById(id: 1) {
                id
                name @include(if: $skip)
                name @skip(if: $skip)
              }
            }
            """);
    }

    [Fact]
    public void Composites_Without_Directives_Are_Merged()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($slug: String!) {
                productBySlug(slug: $slug) {
                    ...ProductFragment1
                    ...ProductFragment2
                }
            }

            fragment ProductFragment1 on Product {
                reviews {
                    nodes {
                        body
                    }
                }
            }

            fragment ProductFragment2 on Product {
                reviews {
                    pageInfo {
                        hasNextPage
                    }
                }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($slug: String!) {
              productBySlug(slug: $slug) {
                reviews {
                  nodes {
                    body
                  }
                  pageInfo {
                    hasNextPage
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void Merge_Fields_With_Aliases()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($slug: String!) {
                productBySlug(slug: $slug) {
                    ... {
                        a: name
                    }
                    a: name
                    name
                    ... {
                        name
                    }
                }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($slug: String!) {
              productBySlug(slug: $slug) {
                a: name
                name
              }
            }
            """);
    }

    [Fact]
    public void Merge_Fusion_Requirements()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
                productById(id: 1) {
                    id @fusion__requirement
                    id @fusion__requirement
                    id @fusion__requirement
                    id @fusion__requirement
                }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition, true);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productById(id: 1) {
                id @fusion__requirement
              }
            }
            """);
    }

    [Fact]
    public void Field_Without_SelectionSet_With_Conditional_Merged_With_Unconditional_Field()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a")  {
                name @skip(if: $skip)
                name
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                name
              }
            }
            """);
    }

    [Fact]
    public void Field_Without_SelectionSet_With_Conditional_Merged_With_Unconditional_Field_In_Different_Parent()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a")  {
                name
              }
              productBySlug(slug: "a")  {
                name @skip(if: $skip)
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                name
              }
            }
            """);
    }

    [Fact]
    public void Field_With_SelectionSet_With_Conditional_Merged_With_Unconditional_Field()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") @skip(if: $skip) {
                name
              }
              productBySlug(slug: "a") {
                description
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                description
                name @skip(if: $skip)
              }
            }
            """);
    }

    [Fact]
    public void Field_With_SelectionSet_With_Conditional_Merged_With_Unconditional_Field_Reversed()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                name
              }
              productBySlug(slug: "a") @skip(if: $skip) {
                description
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                name
                description @skip(if: $skip)
              }
            }
            """);
    }

    [Fact]
    public void Nested_Field_With_Conditional_Merged_With_Unconditional_Field_In_Different_Parent()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                dimension @skip(if: $skip) {
                  height
                }
              }
              productBySlug(slug: "a") {
                dimension {
                  width
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                dimension {
                  width
                  height @skip(if: $skip)
                }
              }
            }
            """);
    }

    [Fact]
    public void Nested_Field_With_Conditional_Merged_With_Unconditional_Field_In_Different_Parent_Reversed()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                dimension {
                  height
                }
              }
              productBySlug(slug: "a") {
                dimension @skip(if: $skip) {
                  width
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                dimension {
                  height
                  width @skip(if: $skip)
                }
              }
            }
            """);
    }

    [Fact]
    public void Parent_Field_With_Conditional_Merged_With_Unconditional_Nested_Field()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") @skip(if: $skip) {
                dimension {
                  height
                }
              }
              productBySlug(slug: "a") {
                dimension {
                  width
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                dimension {
                  width
                  height @skip(if: $skip)
                }
              }
            }
            """);
    }

    [Fact]
    public void Parent_Field_With_Conditional_Merged_With_Unconditional_Nested_Field_Reversed()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                dimension {
                  height
                }
              }
              productBySlug(slug: "a") @skip(if: $skip) {
                dimension {
                  width
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                dimension {
                  height
                  width @skip(if: $skip)
                }
              }
            }
            """);
    }

    [Fact]
    public void Redundant_Conditional_Removed_When_Parent_Has_Same_Conditional()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") @skip(if: $skip) {
                name @skip(if: $skip)
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") @skip(if: $skip) {
                name
              }
            }
            """);
    }

    [Fact]
    public void Redundant_Conditional_Removed_When_Parent_Has_Same_Conditional_In_Different_Parent()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") @skip(if: $skip) {
                name
              }
              productBySlug(slug: "a") {
                name @skip(if: $skip)
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                name @skip(if: $skip)
              }
            }
            """);
    }

    [Fact]
    public void Nested_Fields_With_Conditional_Wrapped_In_InlineFragment()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                dimension @skip(if: $skip) {
                  height
                }
              }
              productBySlug(slug: "a") {
                dimension {
                  width @skip(if: $skip)
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                dimension {
                  ... @skip(if: $skip) {
                    height
                    width
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void Same_Conditionals_In_Different_Order_Are_Normalized()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!, $include: Boolean!) {
              productBySlug(slug: "a")  {
                name @include(if: $include) @skip(if: $skip)
              }
              productBySlug(slug: "a")  {
                name @skip(if: $skip) @include(if: $include)
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!, $include: Boolean!) {
              productBySlug(slug: "a") {
                name @skip(if: $skip) @include(if: $include)
              }
            }
            """);
    }

    [Fact]
    public void Fragment_With_Conditional_Field_Merged_With_Unconditional_Field()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") @skip(if: $skip) {
                name
              }
              ...Fragment1
            }

            fragment Fragment1 on Query {
              productBySlug(slug: "a") {
                description
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                description
                name @skip(if: $skip)
              }
            }
            """);
    }

    [Fact]
    public void FragmentSpread_With_Conditional_Merged_With_Unconditional_Field()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              ... Fragment1 @skip(if: $skip)
              productBySlug(slug: "a") {
                name
              }
            }

            fragment Fragment1 on Query {
              productBySlug(slug: "a") {
                description
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                name
                description @skip(if: $skip)
              }
            }
            """);
    }

    [Fact]
    public void InlineFragment_With_Conditional_On_Same_Type_Merged_With_Unconditional()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              votables: [Votable!]!
            }

            interface Votable {
              viewerCanVote: Boolean!
              voteCount: Int
            }

            type Product implements Votable {
              id: ID!
              viewerCanVote: Boolean!
              voteCount: Int
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              votables {
                ... on Product {
                  viewerCanVote
                  voteCount
                }
                ... on Product @skip(if: $skip) {
                  viewerCanVote
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              votables {
                ... on Product {
                  viewerCanVote
                  voteCount
                }
              }
            }
            """);
    }

    [Fact]
    public void InlineFragment_With_Conditional_On_Same_Type_With_Different_Fields()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              votables: [Votable!]!
            }

            interface Votable {
              viewerCanVote: Boolean!
              voteCount: Int
            }

            type Product implements Votable {
              id: ID!
              viewerCanVote: Boolean!
              voteCount: Int
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              votables {
                ... on Product {
                  voteCount
                }
                ... on Product @skip(if: $skip) {
                  viewerCanVote
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              votables {
                ... on Product {
                  voteCount
                  viewerCanVote @skip(if: $skip)
                }
              }
            }
            """);
    }

    [Fact]
    public void InlineFragment_With_Conditional_Without_TypeCondition_Not_Merged()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              votables: [Votable!]!
            }

            interface Votable {
              viewerCanVote: Boolean!
              voteCount: Int
            }

            type Product implements Votable {
              id: ID!
              viewerCanVote: Boolean!
              voteCount: Int
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              votables {
                ... on Product {
                  voteCount
                }
                ... @skip(if: $skip) {
                  viewerCanVote
                  voteCount
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              votables {
                ... on Product {
                  voteCount
                }
                ... @skip(if: $skip) {
                  viewerCanVote
                  voteCount
                }
              }
            }
            """);
    }

    [Fact]
    public void Nested_InlineFragment_With_Conditional_Merged_Into_Parent()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              votables: [Votable!]!
            }

            interface Votable {
              viewerCanVote: Boolean!
              voteCount: Int
            }

            type Product implements Votable {
              id: ID!
              viewerCanVote: Boolean!
              voteCount: Int
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              votables {
                ... on Product {
                  voteCount
                  ... on Votable {
                    viewerCanVote
                    voteCount @skip(if: $skip)
                  }
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              votables {
                ... on Product {
                  voteCount
                  viewerCanVote
                }
              }
            }
            """);
    }

    [Fact]
    public void Nested_InlineFragment_With_Conditional_On_Parent_And_Child()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              votables: [Votable!]!
            }

            interface Votable {
              viewerCanVote: Boolean!
              voteCount: Int
            }

            type Product implements Votable {
              id: ID!
              viewerCanVote: Boolean!
              voteCount: Int
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              votables {
                ... on Product {
                  voteCount
                  ... on Votable @skip(if: $skip) {
                    viewerCanVote
                    voteCount
                  }
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              votables {
                ... on Product {
                  voteCount
                  viewerCanVote @skip(if: $skip)
                }
              }
            }
            """);
    }

    [Fact]
    public void Multiple_Nested_InlineFragments_With_Different_Conditionals_Not_Merged()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID!
              name: String!
              dimension: Dimension
            }

            type Dimension {
              width: Int!
              height: Int!
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip1: Boolean!, $skip2: Boolean!) {
              productBySlug(slug: "a") {
                name
                ... @skip(if: $skip1) {
                  dimension @skip(if: $skip2) {
                    height
                  }
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip1: Boolean!, $skip2: Boolean!) {
              productBySlug(slug: "a") {
                name
                ... @skip(if: $skip1) {
                  dimension @skip(if: $skip2) {
                    height
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void Multiple_Nested_InlineFragments_With_Different_Conditionals_Merged_When_Field_Unconditional()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID!
              name: String!
              dimension: Dimension
            }

            type Dimension {
              width: Int!
              height: Int!
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip1: Boolean!, $skip2: Boolean!) {
              productBySlug(slug: "a") {
                name
                ... @skip(if: $skip1) {
                  ... @skip(if: $skip2) {
                    name
                    dimension {
                      height
                    }
                  }
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip1: Boolean!, $skip2: Boolean!) {
              productBySlug(slug: "a") {
                name
                ... @skip(if: $skip1) {
                  dimension @skip(if: $skip2) {
                    height
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void Same_Field_With_Different_Conditionals_Not_Merged()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID!
              name: String!
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip1: Boolean!, $skip2: Boolean!) {
              productBySlug(slug: "a") {
                name @skip(if: $skip1)
                name @skip(if: $skip2)
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip1: Boolean!, $skip2: Boolean!) {
              productBySlug(slug: "a") {
                name @skip(if: $skip1)
                name @skip(if: $skip2)
              }
            }
            """);
    }

    [Fact]
    public void InlineFragments_On_Same_Type_With_Different_Conditionals_Not_Merged()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              votables: [Votable!]!
            }

            interface Votable {
              viewerCanVote: Boolean!
              voteCount: Int
            }

            type Product implements Votable {
              id: ID!
              viewerCanVote: Boolean!
              voteCount: Int
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip1: Boolean!,, $skip2: Boolean!) {
              votables {
                ... on Product @skip(if: $skip1) {
                  voteCount
                }
                ... on Product  @skip(if: $skip2) {
                  voteCount
                  viewerCanVote
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip1: Boolean!, $skip2: Boolean!) {
              votables {
                ... on Product @skip(if: $skip1) {
                  voteCount
                }
                ... on Product @skip(if: $skip2) {
                  voteCount
                  viewerCanVote
                }
              }
            }
            """);
    }

    // TODO: We could try to optimize this scenario in the future, by removing
    //       selections from type refinements, if they exist on the base type.
    [Fact]
    public void InlineFragments_With_Different_Conditionals_Merged_When_Field_Unconditional()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              votables: [Votable!]!
            }

            interface Votable {
              viewerCanVote: Boolean!
              voteCount: Int
            }

            type Product implements Votable {
              id: ID!
              viewerCanVote: Boolean!
              voteCount: Int
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip1: Boolean!,, $skip2: Boolean!) {
              votables {
                ... on Product @skip(if: $skip1) {
                  voteCount
                }
                ... on Product @skip(if: $skip2) {
                  voteCount
                  viewerCanVote
                }
                voteCount
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip1: Boolean!, $skip2: Boolean!) {
              votables {
                voteCount
                ... on Product @skip(if: $skip1) {
                  voteCount
                }
                ... on Product @skip(if: $skip2) {
                  voteCount
                  viewerCanVote
                }
              }
            }
            """);
    }

    [Fact]
    public void Field_With_Multiple_Conditionals_Merged_When_Parent_Has_Same_Conditional()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!, $include: Boolean!) {
              productBySlug(slug: "a") @skip(if: $skip) {
                dimension @include(if: $include) @skip(if: $skip) {
                  width
                  height
                }
                dimension @include(if: $include) {
                  primaryWidth: width
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!, $include: Boolean!) {
              productBySlug(slug: "a") @skip(if: $skip) {
                dimension @include(if: $include) {
                  width
                  height
                  primaryWidth: width
                }
              }
            }
            """);
    }

    [Fact]
    public void Field_With_Multiple_Conditionals_Not_Merged_When_Different()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!, $include: Boolean!) {
              productBySlug(slug: "a") {
                dimension @include(if: $include) @skip(if: $skip) {
                  width
                  height
                }
                dimension @include(if: $include) {
                  primaryWidth: width
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!, $include: Boolean!) {
              productBySlug(slug: "a") {
                dimension @skip(if: $skip) @include(if: $include) {
                  width
                  height
                }
                dimension @include(if: $include) {
                  primaryWidth: width
                }
              }
            }
            """);
    }

    [Fact]
    public void Multiple_Nested_InlineFragments_With_Same_Conditional_Merged()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID!
              name: String!
              dimension: Dimension
            }

            type Dimension {
              width: Int!
              height: Int!
              depth: Int!
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                name
                ... @skip(if: $skip) {
                  dimension {
                    ... @skip(if: $skip) {
                      width
                      ... @skip(if: $skip) {
                        height
                        depth
                      }
                    }
                  }
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                name
                dimension @skip(if: $skip) {
                  width
                  height
                  depth
                }
              }
            }
            """);
    }

    [Fact]
    public void InlineFragment_With_Include_And_Skip_Merged_With_Parent_Skip()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!, $include: Boolean!) {
              productBySlug(slug: "a") @skip(if: $skip) {
                name
                ... @include(if: $include) @skip(if: $skip) {
                  description
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!, $include: Boolean!) {
              productBySlug(slug: "a") @skip(if: $skip) {
                name
                description @include(if: $include)
              }
            }
            """);
    }

    [Fact]
    public void Three_Level_Nested_InlineFragments_With_Mixed_Conditionals()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID!
              name: String!
              dimension: Dimension
            }

            type Dimension {
              width: Int!
              height: Int!
              weight: Weight
            }

            type Weight {
              value: Float!
              unit: String!
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip1: Boolean!, $skip2: Boolean!, $skip3: Boolean!) {
              productBySlug(slug: "a") {
                name
                ... @skip(if: $skip1) {
                  dimension {
                    width
                    ... @skip(if: $skip2) {
                      height
                      weight {
                        ... @skip(if: $skip3) {
                          value
                          unit
                        }
                      }
                    }
                  }
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip1: Boolean!, $skip2: Boolean!, $skip3: Boolean!) {
              productBySlug(slug: "a") {
                name
                dimension @skip(if: $skip1) {
                  width
                  ... @skip(if: $skip2) {
                    height
                    weight {
                      ... @skip(if: $skip3) {
                        value
                        unit
                      }
                    }
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void InlineFragments_At_Multiple_Levels_With_Same_Conditional_Merged()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID!
              name: String!
              dimension: Dimension
            }

            type Dimension {
              width: Int!
              height: Int!
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                ... @skip(if: $skip) {
                  name
                }
                dimension {
                  ... @skip(if: $skip) {
                    width
                    height
                  }
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                dimension {
                  ... @skip(if: $skip) {
                    width
                    height
                  }
                }
                name @skip(if: $skip)
              }
            }
            """);
    }

    [Fact]
    public void Sibling_InlineFragments_With_Same_Conditional_Merged()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                name
                ... @skip(if: $skip) {
                  description
                }
                ... @skip(if: $skip) {
                  dimension {
                    width
                  }
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                name
                ... @skip(if: $skip) {
                  description
                  dimension {
                    width
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void Field_With_Conditional_And_Alias_Merged_With_Same_Field_Different_Alias()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                primaryName: name @skip(if: $skip)
                secondaryName: name
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                secondaryName: name
                primaryName: name @skip(if: $skip)
              }
            }
            """);
    }

    [Fact]
    public void Multiple_Fields_With_Same_Conditional_In_InlineFragment()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                name @skip(if: $skip)
                description @skip(if: $skip)
                ... {
                  name
                  description
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                name
                description
              }
            }
            """);
    }

    [Fact]
    public void InlineFragment_With_Conditional_Merged_Across_Multiple_Siblings()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                name
              }
              productBySlug(slug: "a") {
                ... @skip(if: $skip) {
                  description
                }
              }
              productBySlug(slug: "a") {
                dimension {
                  width
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                name
                dimension {
                  width
                }
                description @skip(if: $skip)
              }
            }
            """);
    }

    [Fact]
    public void InlineFragment_And_Field_With_Include_Merged()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($include: Boolean!) {
              productBySlug(slug: "a") {
                name @include(if: $include)
                ... @include(if: $include) {
                  description
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($include: Boolean!) {
              productBySlug(slug: "a") {
                ... @include(if: $include) {
                  name
                  description
                }
              }
            }
            """);
    }

    [Fact]
    public void Complex_Nested_Structure_With_Multiple_Conditional_Levels()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID!
              name: String!
              dimension: Dimension
              tags: [String!]!
            }

            type Dimension {
              width: Int!
              height: Int!
              depth: Int!
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip1: Boolean!, $skip2: Boolean!) {
              productBySlug(slug: "a") {
                name
                ... @skip(if: $skip1) {
                  tags
                  dimension {
                    width
                    ... @skip(if: $skip2) {
                      height
                    }
                  }
                }
                dimension {
                  depth
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert - should merge dimension fields appropriately
        rewritten.MatchInlineSnapshot(
            """
            query($skip1: Boolean!, $skip2: Boolean!) {
              productBySlug(slug: "a") {
                name
                dimension {
                  depth
                  ... @skip(if: $skip1) {
                    width
                    height @skip(if: $skip2)
                  }
                }
                tags @skip(if: $skip1)
              }
            }
            """);
    }

    [Fact]
    public void InlineFragment_With_TypeCondition_And_Without_Both_Conditional()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              votables: [Votable!]!
            }

            interface Votable {
              viewerCanVote: Boolean!
              voteCount: Int
            }

            type Product implements Votable {
              id: ID!
              viewerCanVote: Boolean!
              voteCount: Int
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              votables {
                ... on Product @skip(if: $skip) {
                  voteCount
                }
                ... @skip(if: $skip) {
                  viewerCanVote
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              votables {
                ... @skip(if: $skip) {
                  viewerCanVote
                  ... on Product {
                    voteCount
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void FragmentSpread_And_InlineFragment_With_Same_Conditional()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                name
                ...ProductFields @skip(if: $skip)
                ... @skip(if: $skip) {
                  dimension {
                    width
                  }
                }
              }
            }

            fragment ProductFields on Product {
              description
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                name
                ... @skip(if: $skip) {
                  description
                  dimension {
                    width
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void Field_Arguments_With_Different_Values_And_Conditionals_Not_Merged()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              product1: productBySlug(slug: "a") {
                name
              }
              product2: productBySlug(slug: "b") @skip(if: $skip) {
                name
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              product1: productBySlug(slug: "a") {
                name
              }
              product2: productBySlug(slug: "b") @skip(if: $skip) {
                name
              }
            }
            """);
    }

    [Fact]
    public void Deeply_Nested_InlineFragments_With_Alternating_Conditionals()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID!
              name: String!
              dimension: Dimension
            }

            type Dimension {
              width: Int!
              height: Int!
              weight: Weight
            }

            type Weight {
              value: Float!
              unit: String!
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip1: Boolean!, $skip2: Boolean!) {
              productBySlug(slug: "a") {
                name
                ... @skip(if: $skip1) {
                  dimension {
                    width
                    ... @skip(if: $skip2) {
                      height
                      ... @skip(if: $skip1) {
                        weight {
                          value
                          ... @skip(if: $skip2) {
                            unit
                          }
                        }
                      }
                    }
                  }
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip1: Boolean!, $skip2: Boolean!) {
              productBySlug(slug: "a") {
                name
                dimension @skip(if: $skip1) {
                  width
                  ... @skip(if: $skip2) {
                    height
                    weight {
                      value
                      unit
                    }
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void Remove_Opposite_Child_Conditional_With_Same_Value_Skip_Include()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID!
              name: String!
              dimension: Dimension
            }

            type Dimension {
              width: Int!
              height: Int!
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($conditional: Boolean!) {
              productBySlug(slug: "a") @skip(if: $conditional) {
                name
                dimension @include(if: $conditional) {
                  width
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($conditional: Boolean!) {
              productBySlug(slug: "a") @skip(if: $conditional) {
                name
              }
            }
            """);
    }

    [Fact]
    public void Remove_Opposite_Child_Conditional_With_Same_Value_Include_Skip()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              productBySlug(slug: String!): Product
            }

            type Product {
              id: ID!
              name: String!
              dimension: Dimension
            }

            type Dimension {
              width: Int!
              height: Int!
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($conditional: Boolean!) {
              productBySlug(slug: "a") @include(if: $conditional) {
                name
                dimension @skip(if: $conditional) {
                  width
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($conditional: Boolean!) {
              productBySlug(slug: "a") @include(if: $conditional) {
                name
              }
            }
            """);
    }

    [Fact]
    public void Defer_Stripped_When_Field_Also_Selected_Outside_Defer()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              productBySlug(slug: "a") {
                ... @defer {
                  name
                }
                name
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productBySlug(slug: "a") {
                name
              }
            }
            """);
    }

    [Fact]
    public void Defer_Moves_Down_To_Children_When_Parent_Field_Selected_Outside_Defer()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              productBySlug(slug: "a") {
                ... @defer {
                  dimension {
                    height
                  }
                }
                dimension {
                  width
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productBySlug(slug: "a") {
                dimension {
                  width
                  ... @defer {
                    height
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void Defer_Preserved_When_Field_Only_In_Defer()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              productBySlug(slug: "a") {
                description
                ... @defer {
                  name
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productBySlug(slug: "a") {
                description
                ... @defer {
                  name
                }
              }
            }
            """);
    }

    [Fact]
    public void Defer_With_If_False_Is_Statically_Removed()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              productBySlug(slug: "a") {
                ... @defer(if: false) {
                  name
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productBySlug(slug: "a") {
                name
              }
            }
            """);
    }

    [Fact]
    public void Defer_With_If_True_Is_Canonicalized_To_No_If_But_Not_Merged()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              productBySlug(slug: "a") {
                ... @defer {
                  name
                }
                ... @defer(if: true) {
                  description
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productBySlug(slug: "a") {
                ... @defer {
                  name
                }
                ... @defer {
                  description
                }
              }
            }
            """);
    }

    [Fact]
    public void Defer_With_Different_Labels_Not_Merged()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              productBySlug(slug: "a") {
                ... @defer(label: "a") {
                  name
                }
                ... @defer(label: "b") {
                  description
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productBySlug(slug: "a") {
                ... @defer(label: "a") {
                  name
                }
                ... @defer(label: "b") {
                  description
                }
              }
            }
            """);
    }

    [Fact]
    public void Defer_With_Same_Label_Not_Merged()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              productBySlug(slug: "a") {
                ... @defer(label: "a") {
                  name
                }
                ... @defer(label: "a") {
                  description
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productBySlug(slug: "a") {
                ... @defer(label: "a") {
                  name
                }
                ... @defer(label: "a") {
                  description
                }
              }
            }
            """);
    }

    [Fact]
    public void Defer_With_Different_If_Variables_Not_Merged()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($a: Boolean!, $b: Boolean!) {
              productBySlug(slug: "a") {
                ... @defer(if: $a) {
                  name
                }
                ... @defer(if: $b) {
                  description
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($a: Boolean!, $b: Boolean!) {
              productBySlug(slug: "a") {
                ... @defer(if: $a) {
                  name
                }
                ... @defer(if: $b) {
                  description
                }
              }
            }
            """);
    }

    [Fact]
    public void Defer_With_Same_If_Variable_Not_Merged()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($a: Boolean!) {
              productBySlug(slug: "a") {
                ... @defer(if: $a) {
                  name
                }
                ... @defer(if: $a) {
                  description
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($a: Boolean!) {
              productBySlug(slug: "a") {
                ... @defer(if: $a) {
                  name
                }
                ... @defer(if: $a) {
                  description
                }
              }
            }
            """);
    }

    [Fact]
    public void Nested_Defer_Field_Pulled_Out_When_Selected_Outside()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              productBySlug(slug: "a") {
                ... @defer {
                  dimension {
                    height
                    width
                  }
                }
                dimension {
                  height
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productBySlug(slug: "a") {
                dimension {
                  height
                  ... @defer {
                    width
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void Defer_Inside_Conditional_Pulled_To_Conditional_When_Same_Field_Outside_Defer()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                ... @skip(if: $skip) {
                  ... @defer {
                    name
                  }
                }
                ... @skip(if: $skip) {
                  name
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                name @skip(if: $skip)
              }
            }
            """);
    }

    [Fact]
    public void Defer_Inside_Conditional_Kept_When_Field_Not_Selected_Outside_Defer()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                ... @skip(if: $skip) {
                  ... @defer {
                    name
                  }
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productBySlug(slug: "a") {
                ... @skip(if: $skip) {
                  ... @defer {
                    name
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void Defer_With_Multiple_Children_Only_Overlapping_Pulled_Out()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              productBySlug(slug: "a") {
                ... @defer {
                  name
                  description
                  price
                }
                name
                price
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productBySlug(slug: "a") {
                name
                price
                ... @defer {
                  description
                }
              }
            }
            """);
    }

    [Fact]
    public void Defer_FragmentSpread_Stripped_When_Field_Also_Selected_Outside()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              productBySlug(slug: "a") {
                ...ProductFields @defer
                name
              }
            }

            fragment ProductFields on Product {
              name
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productBySlug(slug: "a") {
                name
              }
            }
            """);
    }

    [Fact]
    public void Defer_On_TypedInlineFragment_Pushed_Down_When_Field_Selected_Outside()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              productBySlug(slug: "a") {
                ... on Product @defer {
                  dimension {
                    height
                  }
                }
                dimension {
                  width
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productBySlug(slug: "a") {
                dimension {
                  width
                  ... @defer {
                    height
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void Defer_On_TypedInlineFragment_With_Refinement_Preserved_When_No_Overlap()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              reviewById(id: 1) {
                id
                ... on Review @defer {
                  body
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              reviewById(id: 1) {
                id
                ... @defer {
                  body
                }
              }
            }
            """);
    }

    [Fact]
    public void Defer_On_TypedInlineFragment_With_Refinement_Stays_On_InlineFragment()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              votables: [Votable!]!
            }

            interface Votable {
              viewerCanVote: Boolean!
              voteCount: Int
            }

            type Product implements Votable {
              id: ID!
              viewerCanVote: Boolean!
              voteCount: Int
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              votables {
                ... on Product @defer {
                  voteCount
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              votables {
                ... on Product @defer {
                  voteCount
                }
              }
            }
            """);
    }

    [Fact]
    public void Defer_On_TypedInlineFragment_With_Refinement_Moves_Down_When_Sibling_Without_Defer()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              votables: [Votable!]!
            }

            interface Votable {
              viewerCanVote: Boolean!
              voteCount: Int
            }

            type Product implements Votable {
              id: ID!
              viewerCanVote: Boolean!
              voteCount: Int
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              votables {
                ... on Product @defer {
                  voteCount
                }
                ... on Product {
                  viewerCanVote
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              votables {
                ... on Product {
                  viewerCanVote
                  ... @defer {
                    voteCount
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void Defer_Nested_Inside_Defer_Field_Pulled_Out_When_Selected_Outside_Outer_Defer()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              productBySlug(slug: "a") {
                ... @defer(label: "outer") {
                  ... @defer(label: "inner") {
                    name
                  }
                }
                name
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productBySlug(slug: "a") {
                name
              }
            }
            """);
    }

    [Fact]
    public void Nested_Defer_With_Same_Identity_Kept_Intact()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              productBySlug(slug: "a") {
                ... @defer {
                  ... @defer {
                    name
                  }
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productBySlug(slug: "a") {
                ... @defer {
                  ... @defer {
                    name
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void Nested_Defer_With_Same_Label_Kept_Intact()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              productBySlug(slug: "a") {
                ... @defer(label: "a") {
                  ... @defer(label: "a") {
                    name
                  }
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productBySlug(slug: "a") {
                ... @defer(label: "a") {
                  ... @defer(label: "a") {
                    name
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void Nested_Defer_With_Different_Labels_Kept_Intact()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              productBySlug(slug: "a") {
                ... @defer(label: "outer") {
                  ... @defer(label: "inner") {
                    name
                  }
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productBySlug(slug: "a") {
                ... @defer(label: "outer") {
                  ... @defer(label: "inner") {
                    name
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void Nested_Defer_With_Field_Already_In_Parent_Defer_Is_Stripped()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              productBySlug(slug: "a") {
                ... @defer {
                  name
                  ... @defer {
                    name
                  }
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productBySlug(slug: "a") {
                ... @defer {
                  name
                }
              }
            }
            """);
    }

    [Fact]
    public void Nested_Defer_With_Some_Fields_Already_In_Parent_Defer_Moves_Down()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              productBySlug(slug: "a") {
                ... @defer {
                  name
                  ... @defer {
                    name
                    description
                  }
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productBySlug(slug: "a") {
                ... @defer {
                  name
                  ... @defer {
                    description
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void Nested_Defer_With_Parent_Composite_Pushed_Down()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = ComposeSchema(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              productBySlug(slug: "a") {
                ... @defer {
                  dimension {
                    height
                  }
                  ... @defer {
                    dimension {
                      width
                    }
                  }
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productBySlug(slug: "a") {
                ... @defer {
                  dimension {
                    height
                    ... @defer {
                      width
                    }
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void RewriteDocument_Should_Throw_GraphQLException_When_FieldIsNotDefinedOnInterface()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              harvest: Harvest
            }

            interface Harvest {
              id: ID!
            }

            type CoffeeHarvest implements Harvest {
              id: ID!
              pendingBonuses: PendingBonus
            }

            type PendingBonus {
              amount: Int!
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              harvest {
                pendingBonuses {
                  amount
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        void Action() => rewriter.RewriteDocument(doc);

        // assert
        var error = Assert.Single(Assert.Throws<GraphQLException>(Action).Errors);
        Assert.Equal("The field 'pendingBonuses' does not exist on the type 'Harvest'.", error.Message);
        Assert.Equal(ErrorCodes.Validation.FieldDoesNotExist, error.Code);
        var location = Assert.Single(error.Locations!);
        Assert.Equal(3, location.Line);
        Assert.Equal(5, location.Column);
    }

    [Fact]
    public void RewriteDocument_Should_Throw_GraphQLException_When_InlineFragmentTypeConditionIsUnknown()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              harvest: Harvest
            }

            interface Harvest {
              id: ID!
            }

            type CoffeeHarvest implements Harvest {
              id: ID!
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              harvest {
                ... on TeaHarvest {
                  id
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        void Action() => rewriter.RewriteDocument(doc);

        // assert
        var error = Assert.Single(Assert.Throws<GraphQLException>(Action).Errors);
        Assert.Equal(
            "An inline fragment on type 'Harvest' has an invalid type condition. "
            + "The type 'TeaHarvest' does not exist.",
            error.Message);
        Assert.Equal(ErrorCodes.Validation.FragmentTypeConditionUnknown, error.Code);
    }

    [Fact]
    public void RewriteDocument_Should_Throw_GraphQLException_When_FragmentTypeConditionIsUnknown()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              harvest: Harvest
            }

            interface Harvest {
              id: ID!
            }

            type CoffeeHarvest implements Harvest {
              id: ID!
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              harvest {
                ... TeaHarvestFields
              }
            }

            fragment TeaHarvestFields on TeaHarvest {
              id
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        void Action() => rewriter.RewriteDocument(doc);

        // assert
        var error = Assert.Single(Assert.Throws<GraphQLException>(Action).Errors);
        Assert.Equal(
            "The fragment 'TeaHarvestFields' has an invalid type condition. "
            + "The type 'TeaHarvest' does not exist.",
            error.Message);
        Assert.Equal(ErrorCodes.Validation.FragmentTypeConditionUnknown, error.Code);
    }

    [Fact]
    public void RewriteDocument_Should_Throw_GraphQLException_When_FragmentSpreadIsNotDefined()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              harvest: Harvest
            }

            interface Harvest {
              id: ID!
            }

            type CoffeeHarvest implements Harvest {
              id: ID!
            }
            """);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
              harvest {
                ... HarvestFields
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        void Action() => rewriter.RewriteDocument(doc);

        // assert
        var error = Assert.Single(Assert.Throws<GraphQLException>(Action).Errors);
        Assert.Equal("A fragment with the name 'HarvestFields' does not exist.", error.Message);
        Assert.Equal(ErrorCodes.Validation.FragmentDoesNotExist, error.Code);
    }

    [Fact]
    public void RewriteDocument_Should_KeepDocumentOrder_When_MutationRootFieldsAreConditioned()
    {
        // arrange
        var schemaDefinition = CreateMutationSchema();

        var doc = Utf8GraphQLParser.Parse(
            """
            mutation($a: Boolean!, $b: Boolean!) {
              first: count(by: 1) @include(if: $a)
              second: count(by: 10) @include(if: $b)
              ...Again @include(if: $b)
              last: count(by: 100)
            }

            fragment Again on Mutation {
              first: count(by: 1)
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            mutation($a: Boolean!, $b: Boolean!) {
              first: count(by: 1) @include(if: $a)
              second: count(by: 10) @include(if: $b)
              first: count(by: 1) @skip(if: $a) @include(if: $b)
              last: count(by: 100)
            }
            """);
    }

    [Fact]
    public void RewriteDocument_Should_MergeLaterSubSelections_When_MutationRootRepeatsResponseName()
    {
        // arrange
        var schemaDefinition = CreateMutationSchema();

        var doc = Utf8GraphQLParser.Parse(
            """
            mutation($x: Boolean!, $y: Boolean!) {
              thing: create @include(if: $x) {
                id
              }
              thing: create @include(if: $y) {
                name
              }
              thing: create {
                title
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            mutation($x: Boolean!, $y: Boolean!) {
              thing: create @include(if: $x) {
                id
                title
                name @include(if: $y)
              }
              thing: create @skip(if: $x) @include(if: $y) {
                name
                title
              }
              ... @skip(if: $x) {
                thing: create @skip(if: $y) {
                  title
                }
              }
            }
            """);
    }

    [Fact]
    public void RewriteDocument_Should_SplitLaterOccurrence_When_EarlierOccurrenceHasSeveralConditions()
    {
        // arrange
        var schemaDefinition = CreateMutationSchema();

        var doc = Utf8GraphQLParser.Parse(
            """
            mutation($x: Boolean!, $y: Boolean!, $z: Boolean!) {
              ... @include(if: $x) {
                total: count(by: 1) @include(if: $y)
              }
              total: count(by: 1) @include(if: $z)
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            mutation($x: Boolean!, $y: Boolean!, $z: Boolean!) {
              ... @include(if: $x) {
                total: count(by: 1) @include(if: $y)
              }
              total: count(by: 1) @skip(if: $x) @include(if: $z)
              ... @include(if: $z) {
                total: count(by: 1) @skip(if: $y) @include(if: $x)
              }
            }
            """);
    }

    [Fact]
    public void RewriteDocument_Should_Throw_GraphQLException_When_MutationFieldRepeatsUnderTooManyConditionCombinations()
    {
        // arrange
        var schemaDefinition = CreateMutationSchema();
        var variables = new List<string>();
        var selections = new List<string>();

        for (var i = 0; i < 8; i++)
        {
            variables.Add($"$v{i}: Boolean!");
            variables.Add($"$w{i}: Boolean!");
            selections.Add($"... @include(if: $v{i}) {{ total: count(by: 1) @include(if: $w{i}) }}");
        }

        var doc = Utf8GraphQLParser.Parse(
            $"mutation({string.Join(", ", variables)}) {{ {string.Join(" ", selections)} }}");

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        void Action() => rewriter.RewriteDocument(doc);

        // assert
        var error = Assert.Single(Assert.Throws<GraphQLException>(Action).Errors);
        Assert.Equal(
            "The repeated mutation field 'total' needs more than 1024 @skip and @include conditions "
            + "to run once in document order.",
            error.Message);
    }

    [Fact]
    public void RewriteDocument_Should_Throw_GraphQLException_When_MutationFieldRepeatsInLongConditionChain()
    {
        // arrange
        var schemaDefinition = CreateMutationSchema();
        var variables = new List<string>();
        var selections = new List<string>();

        for (var i = 0; i < 100; i++)
        {
            variables.Add($"$v{i}: Boolean!");
            selections.Add($"total: count(by: 1) @include(if: $v{i})");
        }

        var doc = Utf8GraphQLParser.Parse(
            $"mutation({string.Join(", ", variables)}) {{ {string.Join(" ", selections)} }}");

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        void Action() => rewriter.RewriteDocument(doc);

        // assert
        var error = Assert.Single(Assert.Throws<GraphQLException>(Action).Errors);
        Assert.Equal(
            "The repeated mutation field 'total' needs more than 1024 @skip and @include conditions "
            + "to run once in document order.",
            error.Message);
    }

    [Fact]
    public void RewriteDocument_Should_KeepGeneralRewrite_When_DeferredSubSelectionWouldRepeatAcrossMutationRoots()
    {
        // arrange
        var schemaDefinition = CreateMutationSchema();

        var doc = Utf8GraphQLParser.Parse(
            """
            mutation($x: Boolean!) {
              thing: create @include(if: $x) {
                id
              }
              thing: create {
                ... @defer(label: "d") {
                  name
                }
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            mutation($x: Boolean!) {
              thing: create {
                id @include(if: $x)
                ... @defer(label: "d") {
                  name
                }
              }
            }
            """);
    }

    [Fact]
    public void RewriteDocument_Should_KeepGeneralRewrite_When_RepeatedSubSelectionSpreadsDeferredFragment()
    {
        // arrange
        var schemaDefinition = CreateMutationSchema();

        var doc = Utf8GraphQLParser.Parse(
            """
            mutation($x: Boolean!, $y: Boolean!) {
              ... @include(if: $x) {
                thing: create @include(if: $y) {
                  id
                }
              }
              thing: create {
                ...Details
              }
            }

            fragment Details on Thing {
              title
              ... @defer(label: "d") {
                name
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            mutation($x: Boolean!, $y: Boolean!) {
              thing: create {
                title
                ... @include(if: $x) {
                  id @include(if: $y)
                }
                ... @defer(label: "d") {
                  name
                }
              }
            }
            """);
    }

    [Fact]
    public void RewriteDocument_Should_KeepDocumentOrder_When_DeferredSubSelectionIsInOneMutationRoot()
    {
        // arrange
        var schemaDefinition = CreateMutationSchema();

        var doc = Utf8GraphQLParser.Parse(
            """
            mutation($x: Boolean!) {
              thing: create @include(if: $x) {
                ... @defer(label: "d") {
                  name
                }
              }
              total: count(by: 1)
              thing: create {
                id
              }
            }
            """);

        // act
        var rewriter = new DocumentRewriter(schemaDefinition);
        var rewritten = rewriter.RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            mutation($x: Boolean!) {
              thing: create @include(if: $x) {
                id
                ... @defer(label: "d") {
                  name
                }
              }
              total: count(by: 1)
              thing: create @skip(if: $x) {
                id
              }
            }
            """);
    }

    private static FusionSchemaDefinition CreateMutationSchema()
        => ComposeSchema(
            """
            type Query {
              thing: Thing
            }

            type Mutation {
              count(by: Int!): Int
              create: Thing
            }

            type Thing {
              id: ID!
              name: String
              title: String
            }
            """);

    [Fact]
    public void Duplicate_Fragment_Spread_Is_Collected_Once()
    {
        // arrange
        var schemaDefinition = ComposeSchema(FileResource.Open("schema1.graphql"));
        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    ...F
                    ...F
                }
            }

            fragment F on Product {
                id
                name
            }
            """);

        // act
        var rewritten = new DocumentRewriter(schemaDefinition).RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productById(id: 1) {
                id
                name
              }
            }
            """);
    }

    [Fact]
    public void Duplicate_Defer_Fragments_Are_Kept_Separate()
    {
        // arrange
        var schemaDefinition = ComposeSchema(FileResource.Open("schema1.graphql"));
        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    id
                    ... @defer {
                        description
                    }
                    ... @defer {
                        description
                    }
                }
            }
            """);

        // act
        var rewritten = new DocumentRewriter(schemaDefinition).RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productById(id: 1) {
                id
                ... @defer {
                  description
                }
                ... @defer {
                  description
                }
              }
            }
            """);
    }

    [Fact]
    public void Deeply_Reused_Fragment_Chain_Collapses_To_Single_Field()
    {
        // arrange
        // a fragment spread into the same selection set more than once is collected once.
        var schemaDefinition = ComposeSchema(FileResource.Open("schema1.graphql"));
        var sb = new System.Text.StringBuilder("{ productById(id: 1) { ...F0 } }");

        for (var i = 0; i < 40; i++)
        {
            sb.Append($" fragment F{i} on Product {{ ...F{i + 1} ...F{i + 1} }}");
        }

        sb.Append(" fragment F40 on Product { id }");
        var doc = Utf8GraphQLParser.Parse(sb.ToString());

        // act
        var rewritten = new DocumentRewriter(schemaDefinition).RewriteDocument(doc);

        // assert
        rewritten.MatchInlineSnapshot(
            """
            {
              productById(id: 1) {
                id
              }
            }
            """);
    }

    [Fact]
    public void RewriteDocument_Should_NotReadListItemsPerSpread_When_FragmentIsSpreadOften()
    {
        // arrange
        var schemaDefinition = ComposeSchema(
            """
            type Query {
              productById(id: ID!): Product
            }

            type Product {
              id: ID!
              name(locales: [String!]): String!
            }
            """);

        // act
        var readsForTwoSpreads = CountListReads(schemaDefinition, spreadCount: 2);
        var readsForTwentySpreads = CountListReads(schemaDefinition, spreadCount: 20);

        // assert
        Assert.Equal(readsForTwoSpreads, readsForTwentySpreads);
    }

    private static int CountListReads(FusionSchemaDefinition schemaDefinition, int spreadCount)
    {
        var aliasedFields = string.Join(
            " ",
            Enumerable.Range(0, spreadCount)
                .Select(i => $$"""p{{i}}: productById(id: 1) { ...Tags }"""));
        var doc = Utf8GraphQLParser.Parse(
            $$"""
            { {{aliasedFields}} }

            fragment Tags on Product {
                name(locales: ["en", "de", "fr"])
            }
            """);

        CountingList? countingList = null;
        var listRewriter = SyntaxRewriter.Create(
            node =>
            {
                if (node is ListValueNode list)
                {
                    countingList = new CountingList(list.Items);

                    return new ListValueNode(list.Location, countingList);
                }

                return node;
            });
        var countedDoc = listRewriter.Rewrite(doc)!;

        new DocumentRewriter(schemaDefinition).RewriteDocument(countedDoc);

        return countingList!.Reads;
    }

    private sealed class CountingList(IReadOnlyList<IValueNode> items) : IReadOnlyList<IValueNode>
    {
        public int Reads { get; private set; }

        public int Count => items.Count;

        public IValueNode this[int index]
        {
            get
            {
                Reads++;

                return items[index];
            }
        }

        public IEnumerator<IValueNode> GetEnumerator()
        {
            foreach (var item in items)
            {
                Reads++;
                yield return item;
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
