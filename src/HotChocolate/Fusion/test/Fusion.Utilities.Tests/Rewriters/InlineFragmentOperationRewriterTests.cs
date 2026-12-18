using System.Collections;
using HotChocolate.Language;
using HotChocolate.Language.Visitors;
using HotChocolate.Types.Mutable.Serialization;

namespace HotChocolate.Fusion.Rewriters;

public sealed class InlineFragmentOperationRewriterTests
{
    [Fact]
    public void Inline_Into_ProductById_SelectionSet()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = SchemaParser.Parse(sourceText);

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
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        var result = rewriter.RewriteDocument(doc, null);

        // assert
        Assert.False(result.HasIncrementalParts);
        result.Document.MatchInlineSnapshot(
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
        var schemaDefinition = SchemaParser.Parse(sourceText);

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
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        var result = rewriter.RewriteDocument(doc, null);

        // assert
        Assert.False(result.HasIncrementalParts);
        result.Document.MatchInlineSnapshot(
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
        var schemaDefinition = SchemaParser.Parse(sourceText);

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
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        var result = rewriter.RewriteDocument(doc, null);

        // assert
        Assert.False(result.HasIncrementalParts);
        result.Document.MatchInlineSnapshot(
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
        var schemaDefinition = SchemaParser.Parse(sourceText);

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
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        var result = rewriter.RewriteDocument(doc, null);

        // assert
        result.Document.MatchInlineSnapshot(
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
    public void Do_Not_Inline_Inline_Fragment_Into_ProductById_SelectionSet()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = SchemaParser.Parse(sourceText);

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
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        var result = rewriter.RewriteDocument(doc, null);

        // assert
        result.Document.MatchInlineSnapshot(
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
    }

    [Fact]
    public void Remove_Statically_Excluded_Fragment()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = SchemaParser.Parse(sourceText);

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
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition, true);
        var result = rewriter.RewriteDocument(doc, null);

        // assert
        result.Document.MatchInlineSnapshot(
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
        var schemaDefinition = SchemaParser.Parse(sourceText);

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
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        var result = rewriter.RewriteDocument(doc, null);

        // assert
        Assert.False(result.HasIncrementalParts);
        result.Document.MatchInlineSnapshot(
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
        var schemaDefinition = SchemaParser.Parse(sourceText);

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
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition, true);
        var result = rewriter.RewriteDocument(doc, null);

        // assert
        result.Document.MatchInlineSnapshot(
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
        var schemaDefinition = SchemaParser.Parse(sourceText);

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
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition, true);
        var result = rewriter.RewriteDocument(doc, null);

        // assert
        result.Document.MatchInlineSnapshot(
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
        var schemaDefinition = SchemaParser.Parse(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    id @include(if: false)
                }
            }
            """);

        // act
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition, true);
        var result = rewriter.RewriteDocument(doc, null);

        // assert
        result.Document.MatchInlineSnapshot(
            """
            {
              productById(id: 1) {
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
        var schemaDefinition = SchemaParser.Parse(sourceText);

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
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition, true);
        var result = rewriter.RewriteDocument(doc, null);

        // assert
        result.Document.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productById(id: 1) {
                id @skip(if: $skip)
                description
              }
            }
            """);
    }

    [Fact]
    public void Leafs_With_Different_Directives_Do_Not_Merge()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = SchemaParser.Parse(sourceText);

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
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        var result = rewriter.RewriteDocument(doc, null);

        // assert
        result.Document.MatchInlineSnapshot(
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
        var schemaDefinition = SchemaParser.Parse(sourceText);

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
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        var result = rewriter.RewriteDocument(doc, null);

        // assert
        result.Document.MatchInlineSnapshot(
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
        var schemaDefinition = SchemaParser.Parse(sourceText);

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
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        var result = rewriter.RewriteDocument(doc, null);

        // assert
        result.Document.MatchInlineSnapshot(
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
        var schemaDefinition = SchemaParser.Parse(sourceText);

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
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition, true);
        var result = rewriter.RewriteDocument(doc, null);

        // assert
        result.Document.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productById(id: 1) {
                id @fusion__requirement
              }
            }
            """);
    }

    [Fact]
    public void Missing_Field_Throws_RewriterException()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = SchemaParser.Parse(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                unknownField(id: 1) {
                    ... {
                        id
                    }
                }
            }
            """);

        // act
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        void Action() => rewriter.RewriteDocument(doc, null);

        // assert
        Assert.Equal(
            "The field 'unknownField' does not exist on the type 'Query'.",
            Assert.Throws<RewriterException>(Action).Message);
    }

    [Fact]
    public void Missing_Inline_Fragment_Type_Throws_RewriterException()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = SchemaParser.Parse(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                ... on UnknownType {
                    id
                }
            }
            """);

        // act
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        void Action() => rewriter.RewriteDocument(doc, null);

        // assert
        Assert.Equal(
            "An inline fragment on type 'Query' has an invalid type condition. The type 'UnknownType' does not exist.",
            Assert.Throws<RewriterException>(Action).Message);
    }

    [Fact]
    public void Missing_Fragment_Type_Throws_RewriterException()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = SchemaParser.Parse(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                ...Fragment
            }

            fragment Fragment on UnknownType {
                id
            }
            """);

        // act
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        void Action() => rewriter.RewriteDocument(doc, null);

        // assert
        Assert.Equal(
            "The fragment 'Fragment' has an invalid type condition. The type 'UnknownType' does not exist.",
            Assert.Throws<RewriterException>(Action).Message);
    }

    [Fact]
    public void Missing_Fragment_Throws_RewriterException()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = SchemaParser.Parse(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    ... UnknownFragment
                }
            }
            """);

        // act
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        void Action() => rewriter.RewriteDocument(doc, null);

        // assert
        Assert.Equal(
            "A fragment with the name 'UnknownFragment' does not exist.",
            Assert.Throws<RewriterException>(Action).Message);
    }

    [Fact]
    public void Single_Include_With_Variable()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = SchemaParser.Parse(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($skip: Boolean!) {
                productById(id: 1) {
                    name @include(if: $skip)
                    id
                }
            }
            """);

        // act
        var rewriter = new InlineFragmentOperationRewriter(
            schemaDefinition,
            removeStaticallyExcludedSelections: true);
        var result = rewriter.RewriteDocument(doc);

        // assert
        result.Document.MatchInlineSnapshot(
            """
            query($skip: Boolean!) {
              productById(id: 1) {
                name @include(if: $skip)
                id
              }
            }
            """);
    }

    [Fact]
    public void Detect_Defer_On_Inline_Fragment()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = SchemaParser.Parse(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    id
                    ... @defer {
                        name
                    }
                }
            }
            """);

        // act
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        var result = rewriter.RewriteDocument(doc);

        // assert
        Assert.True(result.HasIncrementalParts);
    }

    [Fact]
    public void Detect_Defer_On_Fragment_Spread()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = SchemaParser.Parse(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    id
                    ... Product @defer
                }
            }

            fragment Product on Product {
                name
            }
            """);

        // act
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        var result = rewriter.RewriteDocument(doc);

        // assert
        Assert.True(result.HasIncrementalParts);
    }

    [Fact]
    public void Detect_Stream_On_Field()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = SchemaParser.Parse(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    id
                    reviews @stream {
                        nodes {
                            body
                        }
                    }
                }
            }
            """);

        // act
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        var result = rewriter.RewriteDocument(doc);

        // assert
        Assert.True(result.HasIncrementalParts);
    }

    [Fact]
    public void No_Incremental_Parts_Without_Defer_Or_Stream()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = SchemaParser.Parse(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    id
                    name
                    reviews {
                        nodes {
                            body
                        }
                    }
                }
            }
            """);

        // act
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        var result = rewriter.RewriteDocument(doc);

        // assert
        Assert.False(result.HasIncrementalParts);
    }

    [Fact]
    public void Detect_Multiple_Defer_Directives()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = SchemaParser.Parse(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    id
                    ... @defer {
                        name
                    }
                    ... @defer {
                        description
                    }
                }
            }
            """);

        // act
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        var result = rewriter.RewriteDocument(doc);

        // assert
        Assert.True(result.HasIncrementalParts);
    }

    [Fact]
    public void Detect_Defer_And_Stream_Together()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = SchemaParser.Parse(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    id
                    ... @defer {
                        name
                    }
                    reviews @stream {
                        nodes {
                            body
                        }
                    }
                }
            }
            """);

        // act
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        var result = rewriter.RewriteDocument(doc);

        // assert
        Assert.True(result.HasIncrementalParts);
    }

    [Fact]
    public void Detect_Defer_With_Label()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = SchemaParser.Parse(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    id
                    ... @defer(label: "productName") {
                        name
                    }
                }
            }
            """);

        // act
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        var result = rewriter.RewriteDocument(doc);

        // assert
        Assert.True(result.HasIncrementalParts);
    }

    [Fact]
    public void Stream_Not_Reported_When_Field_Is_Statically_Excluded()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = SchemaParser.Parse(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    id
                    reviews @stream @include(if: false) {
                        nodes {
                            body
                        }
                    }
                }
            }
            """);

        // act
        var rewriter = new InlineFragmentOperationRewriter(
            schemaDefinition,
            removeStaticallyExcludedSelections: true);
        var result = rewriter.RewriteDocument(doc);

        // assert
        Assert.False(result.HasIncrementalParts);
        result.Document.MatchInlineSnapshot(
            """
            {
              productById(id: 1) {
                id
              }
            }
            """);
    }

    [Fact]
    public void Defer_Not_Reported_When_Inline_Fragment_Is_Statically_Excluded()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = SchemaParser.Parse(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    id
                    ... @defer @include(if: false) {
                        name
                    }
                }
            }
            """);

        // act
        var rewriter = new InlineFragmentOperationRewriter(
            schemaDefinition,
            removeStaticallyExcludedSelections: true);
        var result = rewriter.RewriteDocument(doc);

        // assert
        Assert.False(result.HasIncrementalParts);
        result.Document.MatchInlineSnapshot(
            """
            {
              productById(id: 1) {
                id
              }
            }
            """);
    }

    [Fact]
    public void Literal_If_False_On_Defer_Or_Stream_Does_Not_Report_Incremental_Parts()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = SchemaParser.Parse(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    id
                    ... @defer(if: false) {
                        name
                    }
                    reviews @stream(if: false) {
                        nodes {
                            body
                        }
                    }
                }
            }
            """);

        // act
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        var result = rewriter.RewriteDocument(doc);

        // assert
        Assert.False(result.HasIncrementalParts);
    }

    [Fact]
    public void Defer_With_Variable_If_Still_Counts_As_Incremental()
    {
        // arrange
        var sourceText = FileResource.Open("schema1.graphql");
        var schemaDefinition = SchemaParser.Parse(sourceText);

        var doc = Utf8GraphQLParser.Parse(
            """
            query($shouldDefer: Boolean!) {
                productById(id: 1) {
                    id
                    ... @defer(if: $shouldDefer) {
                        name
                    }
                }
            }
            """);

        // act
        var rewriter = new InlineFragmentOperationRewriter(schemaDefinition);
        var result = rewriter.RewriteDocument(doc);

        // assert
        Assert.True(result.HasIncrementalParts);
    }

    [Fact]
    public void Duplicate_Fragment_Spread_Is_Collected_Once()
    {
        // arrange
        var schemaDefinition = SchemaParser.Parse(FileResource.Open("schema1.graphql"));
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
        var result = new InlineFragmentOperationRewriter(schemaDefinition).RewriteDocument(doc);

        // assert
        Assert.False(result.HasIncrementalParts);
        result.Document.MatchInlineSnapshot(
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
    public void Duplicate_Fragment_Spread_Through_Nested_Fragments_Is_Collected_Once()
    {
        // arrange
        var schemaDefinition = SchemaParser.Parse(FileResource.Open("schema1.graphql"));
        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    ...F
                }
            }

            fragment F on Product {
                ...G
                ...G
            }

            fragment G on Product {
                id
                name
            }
            """);

        // act
        var result = new InlineFragmentOperationRewriter(schemaDefinition).RewriteDocument(doc);

        // assert
        result.Document.MatchInlineSnapshot(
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
        var schemaDefinition = SchemaParser.Parse(FileResource.Open("schema1.graphql"));
        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    id
                    ... @defer {
                        name
                    }
                    ... @defer {
                        name
                    }
                }
            }
            """);

        // act
        var result = new InlineFragmentOperationRewriter(schemaDefinition).RewriteDocument(doc);

        // assert
        Assert.True(result.HasIncrementalParts);
        result.Document.MatchInlineSnapshot(
            """
            {
              productById(id: 1) {
                id
                ... @defer {
                  name
                }
                ... @defer {
                  name
                }
              }
            }
            """);
    }

    [Fact]
    public void Deferred_Fragment_Spread_Is_Kept_As_Inline_Fragment()
    {
        // arrange
        var schemaDefinition = SchemaParser.Parse(FileResource.Open("schema1.graphql"));
        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    id
                    ...F @defer
                }
            }

            fragment F on Product {
                name
            }
            """);

        // act
        var result = new InlineFragmentOperationRewriter(schemaDefinition).RewriteDocument(doc);

        // assert
        Assert.True(result.HasIncrementalParts);
        result.Document.MatchInlineSnapshot(
            """
            {
              productById(id: 1) {
                id
                ... on Product @defer {
                  name
                }
              }
            }
            """);
    }

    [Fact]
    public void Nested_Defer_Is_Preserved()
    {
        // arrange
        var schemaDefinition = SchemaParser.Parse(FileResource.Open("schema1.graphql"));
        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    id
                    ... @defer {
                        name
                        ... @defer {
                            description
                        }
                    }
                }
            }
            """);

        // act
        var result = new InlineFragmentOperationRewriter(schemaDefinition).RewriteDocument(doc);

        // assert
        Assert.True(result.HasIncrementalParts);
        result.Document.MatchInlineSnapshot(
            """
            {
              productById(id: 1) {
                id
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
    public void Repeated_Spread_With_Different_Directives_Is_Kept_Separate()
    {
        // arrange
        var schemaDefinition = SchemaParser.Parse(FileResource.Open("schema1.graphql"));
        var doc = Utf8GraphQLParser.Parse(
            """
            {
                productById(id: 1) {
                    ...F @include(if: true)
                    ...F @skip(if: true)
                }
            }

            fragment F on Product {
                id
            }
            """);

        // act
        var result = new InlineFragmentOperationRewriter(schemaDefinition).RewriteDocument(doc);

        // assert
        result.Document.MatchInlineSnapshot(
            """
            {
              productById(id: 1) {
                ... on Product @include(if: true) {
                  id
                }
                ... on Product @skip(if: true) {
                  id
                }
              }
            }
            """);
    }

    [Fact]
    public void Fragment_Reused_Under_Multiple_Aliases_Is_Expanded_For_Each()
    {
        // arrange
        var schemaDefinition = SchemaParser.Parse(FileResource.Open("schema1.graphql"));
        var doc = Utf8GraphQLParser.Parse(
            """
            {
                a: productById(id: 1) {
                    ...F
                }
                b: productById(id: 2) {
                    ...F
                }
            }

            fragment F on Product {
                id
                name
            }
            """);

        // act
        var result = new InlineFragmentOperationRewriter(schemaDefinition).RewriteDocument(doc);

        // assert
        result.Document.MatchInlineSnapshot(
            """
            {
              a: productById(id: 1) {
                id
                name
              }
              b: productById(id: 2) {
                id
                name
              }
            }
            """);
    }

    [Fact]
    public void Deeply_Reused_Fragment_Chain_Collapses_To_Single_Field()
    {
        // arrange
        // a fragment spread into the same selection set more than once is collected once.
        var schemaDefinition = SchemaParser.Parse(FileResource.Open("schema1.graphql"));
        var sb = new System.Text.StringBuilder("{ productById(id: 1) { ...F0 } }");

        for (var i = 0; i < 40; i++)
        {
            sb.Append($" fragment F{i} on Product {{ ...F{i + 1} ...F{i + 1} }}");
        }

        sb.Append(" fragment F40 on Product { id }");
        var doc = Utf8GraphQLParser.Parse(sb.ToString());

        // act
        var result = new InlineFragmentOperationRewriter(schemaDefinition).RewriteDocument(doc);

        // assert
        result.Document.MatchInlineSnapshot(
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
        var schemaDefinition = SchemaParser.Parse(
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

    private static int CountListReads(ISchemaDefinition schemaDefinition, int spreadCount)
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

        new InlineFragmentOperationRewriter(schemaDefinition).RewriteDocument(countedDoc);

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
