using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Options;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.CompositionTestHelper;

namespace HotChocolate.Fusion.Satisfiability;

public sealed class SatisfiabilityRequireReentryTests
{
    [Theory]
    [InlineData("a", "b")]
    [InlineData("A", "B")]
    [InlineData("orderService", "customerService")]
    public void Compose_Should_Succeed_When_NestedRequiredFieldReentersRequiringSchema(
        string requiringSchemaName,
        string otherSchemaName)
    {
        // arrange
        SourceSchemaText[] sourceSchemas =
        [
            new SourceSchemaText(
                requiringSchemaName,
                """
                type Query {
                    orderById(id: ID!): Order @lookup @internal
                    customerById(id: ID!): Customer @lookup @internal
                }

                type Order {
                    id: ID! @shareable
                    price(discount: Int @require(field: "customer.discount")): Int
                }

                type Customer {
                    id: ID! @shareable
                    discount: Int
                }
                """),
            new SourceSchemaText(
                otherSchemaName,
                """
                type Query {
                    orders: [Order]
                }

                type Order {
                    id: ID! @shareable
                    customer: Customer
                }

                type Customer {
                    id: ID! @shareable
                }
                """)
        ];

        // act
        var (result, log) = ComposeSourceSchemas(sourceSchemas);

        // assert
        Assert.True(result.IsSuccess);
        Assert.Empty(log);
    }

    [Fact]
    public void Compose_Should_Succeed_When_TwoNestedRequiredLevelsReenterRequiringSchema()
    {
        // arrange
        SourceSchemaText[] sourceSchemas =
        [
            new SourceSchemaText(
                "a",
                """
                type Query {
                    orderById(id: ID!): Order @lookup @internal
                    customerById(id: ID!): Customer @lookup @internal
                }

                type Order {
                    id: ID! @shareable
                    shippingCost(city: String @require(field: "customer.address.city")): Int
                }

                type Customer {
                    id: ID! @shareable
                    address: Address
                }

                type Address {
                    city: String
                }
                """),
            new SourceSchemaText(
                "b",
                """
                type Query {
                    orders: [Order]
                }

                type Order {
                    id: ID! @shareable
                    customer: Customer
                }

                type Customer {
                    id: ID! @shareable
                }
                """)
        ];

        // act
        var (result, log) = ComposeSourceSchemas(sourceSchemas);

        // assert
        Assert.True(result.IsSuccess);
        Assert.Empty(log);
    }

    [Fact]
    public void Compose_Should_Succeed_When_NestedRequiredFieldReentersRequiringSchemaBelowInterface()
    {
        // arrange
        SourceSchemaText[] sourceSchemas =
        [
            new SourceSchemaText(
                "a",
                """
                type Query {
                    orderById(id: ID!): Order @lookup @internal
                    customerById(id: ID!): Customer @lookup @internal
                }

                interface Person {
                    id: ID!
                    discount: Int
                }

                type Order {
                    id: ID! @shareable
                    price(discount: Int @require(field: "customer.discount")): Int
                }

                type Customer implements Person {
                    id: ID! @shareable
                    discount: Int
                }
                """),
            new SourceSchemaText(
                "b",
                """
                type Query {
                    orders: [Order]
                }

                interface Person {
                    id: ID!
                }

                type Order {
                    id: ID! @shareable
                    customer: Person
                }

                type Customer implements Person {
                    id: ID! @shareable
                }
                """)
        ];

        // act
        var (result, log) = ComposeSourceSchemas(sourceSchemas);

        // assert
        Assert.True(result.IsSuccess);
        Assert.Empty(log);
    }

    [Fact]
    public void Validate_Should_Succeed_When_RequiringSchemaServesIntermediateAndOtherSchemaServesLeaf()
    {
        // arrange
        var merger = new SourceSchemaMerger(
            CreateSchemaDefinitions(
            [
                """
                # Schema A
                type Query {
                    orders: [Order]
                    orderById(id: ID!): Order @lookup @internal
                }

                type Order {
                    id: ID! @shareable
                    customer: Customer
                    price(discount: Int @require(field: "customer.discount")): Int
                }

                type Customer {
                    id: ID! @shareable
                }
                """,
                """
                # Schema B
                type Query {
                    customerById(id: ID!): Customer @lookup @internal
                }

                type Customer {
                    id: ID! @shareable
                    discount: Int
                }
                """
            ]),
            new SourceSchemaMergerOptions { AddFusionDefinitions = false });

        var schema = merger.Merge().Value;
        var log = new CompositionLog();
        var options = new SatisfiabilityOptions { IncludeSatisfiabilityPaths = true };
        var satisfiabilityValidator = new SatisfiabilityValidator(schema, log, options);

        // act
        var result = satisfiabilityValidator.Validate();

        // assert
        Assert.True(result.IsSuccess);
        Assert.Empty(log);
    }

    [Fact]
    public void Validate_Should_Fail_When_RequiringSchemaServesIntermediateWithoutLookupForDeclaringType()
    {
        // arrange
        var schema = MergeWithoutFusionDefinitions(
        [
            """
            # Schema A
            type Query {
                orders: [Order]
            }

            type Order {
                id: ID! @shareable
                customer: Customer
                price(discount: Int @require(field: "customer.discount")): Int
            }

            type Customer {
                id: ID! @shareable
            }
            """,
            """
            # Schema B
            type Query {
                customerById(id: ID!): Customer @lookup @internal
            }

            type Customer {
                id: ID! @shareable
                discount: Int
            }
            """
        ]);
        var log = new CompositionLog();
        var options = new SatisfiabilityOptions { IncludeSatisfiabilityPaths = true };

        // act
        var result = new SatisfiabilityValidator(schema, log, options).Validate();

        // assert
        Assert.True(result.IsFailure);
        log.Select(e => e.Message).MatchInlineSnapshots(
        [
            """
            Unable to access the field 'Order.price' on path 'A:Query.orders<Order>'.
              Unable to satisfy the requirement '{ customer { discount } }' on field 'A:Order.price<Int>'.
                The field 'Order.price' in schema 'A' requires data from another schema, but schema 'A' has no lookup for type 'Order' that could resolve the field once the required data has been fetched.
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_RequiringSchemaServesEveryFieldOfPath()
    {
        // arrange
        var schema = MergeWithoutFusionDefinitions(
        [
            """
            # Schema A
            type Query {
                orders: [Order]
                orderById(id: ID!): Order @lookup @internal
            }

            type Order {
                id: ID! @shareable
                customer: Customer
                price(discount: Int @require(field: "customer.discount")): Int
            }

            type Customer {
                id: ID! @shareable
                discount: Int
            }
            """,
            """
            # Schema B
            type Query {
                customerById(id: ID!): Customer @lookup @internal
            }

            type Customer {
                id: ID! @shareable
            }
            """
        ]);
        var log = new CompositionLog();
        var options = new SatisfiabilityOptions { IncludeSatisfiabilityPaths = true };

        // act
        var result = new SatisfiabilityValidator(schema, log, options).Validate();

        // assert
        Assert.True(result.IsFailure);
        log.Select(e => e.Message).MatchInlineSnapshots(
        [
            """
            Unable to access the field 'Order.price' on path 'A:Query.orders<Order>'.
              Unable to satisfy the requirement '{ customer { discount } }' on field 'A:Order.price<Int>'.
                Unable to satisfy the requirement 'customer { discount }'.
                  Unable to access the required field 'Order.customer' on path 'A:Query.orders<Order>'.
                    Unable to access the required field 'Customer.discount' on path 'A:Query.orders<Order> -> A:Order.customer<Customer>'.
                      No other schemas contain the field 'Customer.discount'.
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_NoOtherSchemaReachesLeafBelowServedIntermediate()
    {
        // arrange
        var schema = MergeWithoutFusionDefinitions(
        [
            """
            # Schema A
            type Query {
                orders: [Order]
                orderById(id: ID!): Order @lookup @internal
            }

            type Order {
                id: ID! @shareable
                customer: Customer
                price(discount: Int @require(field: "customer.discount")): Int
            }

            type Customer {
                id: ID! @shareable
            }
            """,
            """
            # Schema B
            type Query {
                customers: [Customer]
            }

            type Customer {
                id: ID! @shareable
                discount: Int
            }
            """
        ]);
        var log = new CompositionLog();
        var options = new SatisfiabilityOptions { IncludeSatisfiabilityPaths = true };

        // act
        var result = new SatisfiabilityValidator(schema, log, options).Validate();

        // assert
        Assert.True(result.IsFailure);
        log.Select(e => e.Message).MatchInlineSnapshots(
        [
            """
            Unable to access the field 'Order.price' on path 'A:Query.orders<Order>'.
              Unable to satisfy the requirement '{ customer { discount } }' on field 'A:Order.price<Int>'.
                Unable to satisfy the requirement 'customer { discount }'.
                  Unable to access the required field 'Order.customer' on path 'A:Query.orders<Order>'.
                    Unable to access the required field 'Customer.discount' on path 'A:Query.orders<Order> -> A:Order.customer<Customer>'.
                      Unable to transition between schemas 'A' and 'B' for access to required field 'B:Customer.discount<Int>'.
                        No lookups found for type 'Customer' in schema 'B'.
            """,
            """
            Unable to access the field 'Customer.discount' on path 'A:Query.orders<Order> -> A:Order.customer<Customer>'.
              Unable to transition between schemas 'A' and 'B' for access to field 'B:Customer.discount<Int>'.
                No lookups found for type 'Customer' in schema 'B'.
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_RequiringSchemaServesFieldAboveTypeName()
    {
        // arrange
        var schema = MergeWithoutFusionDefinitions(
        [
            """
            # Schema A
            type Query {
                posts: [Post]
                postById(id: ID!): Post @lookup @internal
            }

            type Post {
                id: ID! @shareable
                author: Author
                summary(kind: String @require(field: "author.__typename")): String
            }

            type Author {
                id: ID! @shareable
            }
            """,
            """
            # Schema B
            type Query {
                authorById(id: ID!): Author @lookup @internal
            }

            type Author {
                id: ID! @shareable
                name: String
            }
            """
        ]);
        var log = new CompositionLog();
        var options = new SatisfiabilityOptions { IncludeSatisfiabilityPaths = true };

        // act
        var result = new SatisfiabilityValidator(schema, log, options).Validate();

        // assert
        Assert.True(result.IsFailure);
        log.Select(e => e.Message).MatchInlineSnapshots(
        [
            """
            Unable to access the field 'Post.summary' on path 'A:Query.posts<Post>'.
              Unable to satisfy the requirement '{ author { __typename } }' on field 'A:Post.summary<String>'.
                Unable to satisfy the requirement 'author { __typename }'.
                  Unable to access the required field 'Post.author' on path 'A:Query.posts<Post>'.
                    Unable to access the required field 'Author.__typename' on path 'A:Query.posts<Post> -> A:Post.author<Author>'.
                      No other schemas contain the field 'Author.__typename'.
            """
        ]);
    }

    [Theory]
    [InlineData(NodeResolution.Gateway)]
    [InlineData(NodeResolution.SourceSchema)]
    public void Compose_Should_Succeed_When_NodeBranchRequirementReentersRequiringSchema(
        NodeResolution nodeResolution)
    {
        // arrange
        SourceSchemaText[] sourceSchemas =
        [
            new SourceSchemaText(
                "a",
                """
                type Query {
                    node(id: ID!): Node @lookup @shareable
                }

                interface Node {
                    id: ID!
                }

                type Chat implements Node @key(fields: "id") {
                    id: ID!
                    title: String
                    summary(text: String @require(field: "text")): String
                }
                """),
            new SourceSchemaText(
                "b",
                """
                type Query {
                    chatById(id: ID!): Chat @lookup @internal
                }

                type Chat @key(fields: "id") {
                    id: ID! @external
                    text: String!
                }
                """)
        ];

        var log = new CompositionLog();
        var composer = new SchemaComposer(
            sourceSchemas,
            new SchemaComposerOptions
            {
                Merger =
                {
                    EnableGlobalObjectIdentification = true,
                    NodeResolution = nodeResolution
                },
                Satisfiability = { IncludeSatisfiabilityPaths = true }
            },
            log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        Assert.Empty(log);
    }

    private static MutableSchemaDefinition MergeWithoutFusionDefinitions(string[] sdl)
        => new SourceSchemaMerger(
            CreateSchemaDefinitions(sdl),
            new SourceSchemaMergerOptions { AddFusionDefinitions = false }).Merge().Value;
}
