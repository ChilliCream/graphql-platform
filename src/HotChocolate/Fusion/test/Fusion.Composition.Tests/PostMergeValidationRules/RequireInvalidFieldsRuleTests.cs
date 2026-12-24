using HotChocolate.Fusion.Logging;
using static HotChocolate.Fusion.CompositionTestHelper;

namespace HotChocolate.Fusion.PostMergeValidationRules;

public sealed class RequireInvalidFieldsRuleTests : RuleTestBase
{
    protected override object Rule { get; } = new RequireInvalidFieldsRule();

    // In the following example, the @require directive's "field" argument is a valid selection set
    // and satisfies the rule.
    [Fact]
    public void Validate_RequireValidFields_Succeeds()
    {
        AssertValid(
        [
            """
            # Schema A
            type User @key(fields: "id") {
                id: ID!
                profile(name: String @require(field: "name")): Profile
            }

            type Profile {
                id: ID!
                name: String
            }
            """,
            """
            # Schema B
            type User @key(fields: "id") {
                id: ID!
                name: String
            }
            """
        ]);
    }

    // In this example, the "field" argument references fields from another source schema.
    [Fact]
    public void Validate_RequireValidFieldsAcrossSchemas_Succeeds()
    {
        AssertValid(
        [
            """
            type Product {
                id: ID!
                delivery(
                    zip: String!
                    dimension: ProductDimensionInput!
                        @require(field: "{ productSize: dimension.size, productWeight: dimension.weight }")
                ): DeliveryEstimates
            }

            input ProductDimensionInput {
                productSize: Int!
                productWeight: Int!
            }
            """,
            """
            type Product {
                dimension: ProductDimension!
            }

            type ProductDimension {
                size: Int!
                weight: Int!
            }
            """
        ]);
    }

    // In the following example, the @require directive's "field" argument references a field with a
    // list type.
    [Fact]
    public void Validate_RequireValidFieldsListType_Succeeds()
    {
        AssertValid(
        [
            """
            type CartDiscount {
                channels(channelIds: [ID!]! @require(field: "channelIds")): ChannelConnection!
                id: ID!
            }
            """,
            """
            type CartDiscount {
                id: ID!
                name: String!
                channelIds: [ID!]!
            }
            """
        ]);
    }

    // In the following example, the @require directive traverses a list-typed intermediate
    // ("lines") using FieldSelectionMap list syntax ("lines[{ ... }]"). This is the shape generated
    // for an Apollo @requires whose selection path crosses a list, and it satisfies the rule.
    [Fact]
    public void Validate_RequireValidFieldsNestedListIntermediate_Succeeds()
    {
        AssertValid(
        [
            """
            type Order @key(fields: "id") {
                id: ID!
                summary(
                    info: OrderInfoInput
                        @require(field: "{ lines: info.lines[{ sku: sku }] }")
                ): Boolean
            }

            input OrderInfoInput {
                lines: [OrderLineInput]
            }

            input OrderLineInput {
                sku: ID
            }
            """,
            """
            type Order @key(fields: "id") {
                id: ID!
                info: Info
            }

            type Info {
                lines: [Line]
            }

            type Line {
                sku: ID
            }
            """
        ]);
    }

    // In this example, the @require directive references a field ("unknownField") that does not
    // exist on the parent type ("Book"), causing a REQUIRE_INVALID_FIELDS error.
    [Fact]
    public void Validate_RequireInvalidFields_Fails()
    {
        AssertInvalid(
            [
                """
                type Book {
                    id: ID!
                    pages(pageSize: Int @require(field: "unknownField")): Int
                }
                """
            ],
            [
                """
                {
                    "message": "The @require directive on argument 'Book.pages(pageSize:)' in schema 'A' specifies an invalid field selection against the composed schema.",
                    "code": "REQUIRE_INVALID_FIELDS",
                    "severity": "Error",
                    "coordinate": "Book.pages(pageSize:)",
                    "member": "require",
                    "schema": "A",
                    "extensions": {
                        "errors": [
                            "The field 'unknownField' does not exist on the type 'Book'."
                        ]
                    }
                }
                """
            ]);
    }

    // In the following example, the @require directive references a field from itself (Book.size)
    // which is not allowed. This results in a REQUIRE_INVALID_FIELDS error.
    [Fact]
    public void Validate_RequireInvalidFieldsReferenceToLocalField_Fails()
    {
        AssertInvalid(
            [
                """
                type Book {
                    id: ID!
                    size: Int
                    pages(pageSize: Int @require(field: "size")): Int
                }
                """
            ],
            [
                """
                {
                    "message": "The @require directive on argument 'Book.pages(pageSize:)' in schema 'A' specifies an invalid field selection against the composed schema.",
                    "code": "REQUIRE_INVALID_FIELDS",
                    "severity": "Error",
                    "coordinate": "Book.pages(pageSize:)",
                    "member": "require",
                    "schema": "A",
                    "extensions": {
                        "errors": [
                            "The required path 'Book.size' selects only fields that the requiring source schema 'A' serves."
                        ]
                    }
                }
                """
            ]);
    }

    // A constant argument on a required field is valid when it matches the field's argument
    // definition.
    [Fact]
    public void Validate_RequireFieldWithValidArgument_Succeeds()
    {
        AssertValid(
        [
            """
            # Schema A
            type Product @key(fields: "id") {
                id: ID!
                shippingCost(size: Int! @require(field: "dimension(unit: METRIC)")): Float
            }
            """,
            """
            # Schema B
            type Product @key(fields: "id") {
                id: ID!
                dimension(unit: Unit!): Int!
            }

            enum Unit { METRIC IMPERIAL }
            """
        ]);
    }

    // The @require field selection map references a constant argument that does not exist on the
    // field.
    [Fact]
    public void Validate_RequireFieldWithUnknownArgument_Fails()
    {
        AssertInvalid(
            [
                """
                # Schema A
                type Product @key(fields: "id") {
                    id: ID!
                    shippingCost(size: Int! @require(field: "dimension(scale: METRIC)")): Float
                }
                """,
                """
                # Schema B
                type Product @key(fields: "id") {
                    id: ID!
                    dimension(unit: Unit!): Int!
                }

                enum Unit { METRIC IMPERIAL }
                """
            ],
            [
                """
                {
                    "message": "The @require directive on argument 'Product.shippingCost(size:)' in schema 'A' specifies an invalid field selection against the composed schema.",
                    "code": "REQUIRE_INVALID_FIELDS",
                    "severity": "Error",
                    "coordinate": "Product.shippingCost(size:)",
                    "member": "require",
                    "schema": "A",
                    "extensions": {
                        "errors": [
                            "The argument 'scale' does not exist on field 'Product.dimension'.",
                            "The required argument 'unit' on field 'Product.dimension' was not provided."
                        ]
                    }
                }
                """
            ]);
    }

    // Referencing a field that exists in both the current schema and another schema.
    [Fact]
    public void Validate_RequireInvalidFieldsReferenceToLocalAndRemoteField_Fails()
    {
        AssertInvalid(
            [
                """
                type Book {
                    id: ID!
                    size: Int
                    pages(pageSize: Int @require(field: "size")): Int
                }
                """,
                """
                type Book {
                    id: ID!
                    size: Int
                }
                """
            ],
            [
                """
                {
                    "message": "The @require directive on argument 'Book.pages(pageSize:)' in schema 'A' specifies an invalid field selection against the composed schema.",
                    "code": "REQUIRE_INVALID_FIELDS",
                    "severity": "Error",
                    "coordinate": "Book.pages(pageSize:)",
                    "member": "require",
                    "schema": "A",
                    "extensions": {
                        "errors": [
                            "The required path 'Book.size' selects only fields that the requiring source schema 'A' serves."
                        ]
                    }
                }
                """
            ]);
    }

    [Fact]
    public void Validate_Should_Succeed_When_FirstLevelFieldIsExternalInRequiringSchema()
    {
        AssertValid(
        [
            """
            type Book {
                id: ID!
                size: Int @external
                pages(pageSize: Int @require(field: "size")): Int
            }
            """,
            """
            type Book {
                id: ID!
                size: Int
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Succeed_When_NestedFieldIsServedByRequiringSchema()
    {
        AssertValid(
        [
            """
            type Order {
                id: ID!
                price(discount: Int @require(field: "customer.discount")): Int
            }

            type Customer {
                id: ID!
                discount: Int
            }
            """,
            """
            type Order {
                id: ID!
                customer: Customer
            }

            type Customer {
                id: ID!
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Succeed_When_FirstLevelIntermediateIsExternalInRequiringSchema()
    {
        AssertValid(
        [
            """
            type Order {
                id: ID!
                customer: Customer @external
                price(discount: Int @require(field: "customer.discount")): Int
            }

            type Customer {
                id: ID!
                discount: Int
            }
            """,
            """
            type Order {
                id: ID!
                customer: Customer
            }

            type Customer {
                id: ID!
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_RequiringSchemaServesIntermediateAndLeaf()
    {
        AssertInvalid(
            [
                """
                type Order {
                    id: ID!
                    customer: Customer
                    price(discount: Int @require(field: "customer.discount")): Int
                }

                type Customer {
                    id: ID!
                    discount: Int
                }
                """,
                """
                type Customer {
                    id: ID!
                    name: String
                }
                """
            ],
            [
                """
                {
                    "message": "The @require directive on argument 'Order.price(discount:)' in schema 'A' specifies an invalid field selection against the composed schema.",
                    "code": "REQUIRE_INVALID_FIELDS",
                    "severity": "Error",
                    "coordinate": "Order.price(discount:)",
                    "member": "require",
                    "schema": "A",
                    "extensions": {
                        "errors": [
                            "The required path 'Order.customer.discount' selects only fields that the requiring source schema 'A' serves."
                        ]
                    }
                }
                """
            ]);
    }

    [Fact]
    public void Validate_Should_Succeed_When_RequiringSchemaServesIntermediateAndOtherSchemaServesLeaf()
    {
        AssertValid(
        [
            """
            type Order {
                id: ID!
                customer: Customer
                price(discount: Int @require(field: "customer.discount")): Int
            }

            type Customer {
                id: ID!
            }
            """,
            """
            type Customer {
                id: ID!
                discount: Int
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_IntermediateIsSharedAndRequiringSchemaServesLeaf()
    {
        AssertInvalid(
            [
                """
                type Order {
                    id: ID!
                    customer: Customer
                    price(discount: Int @require(field: "customer.discount")): Int
                }

                type Customer {
                    id: ID!
                    discount: Int
                }
                """,
                """
                type Order {
                    id: ID!
                    customer: Customer
                }

                type Customer {
                    id: ID!
                }
                """
            ],
            [
                """
                {
                    "message": "The @require directive on argument 'Order.price(discount:)' in schema 'A' specifies an invalid field selection against the composed schema.",
                    "code": "REQUIRE_INVALID_FIELDS",
                    "severity": "Error",
                    "coordinate": "Order.price(discount:)",
                    "member": "require",
                    "schema": "A",
                    "extensions": {
                        "errors": [
                            "The required path 'Order.customer.discount' selects only fields that the requiring source schema 'A' serves."
                        ]
                    }
                }
                """
            ]);
    }

    [Fact]
    public void Validate_Should_ReportServedPathsInSelectionOrder_When_RequiringSchemaServesSeveral()
    {
        AssertInvalid(
            [
                """
                type Product {
                    id: ID!
                    weight: Int
                    dimension: Dimension
                    shippingCost(
                        input: ShippingInput
                            @require(field: "{ weight: weight, size: dimension.size }")
                    ): Int
                }

                type Dimension {
                    size: Int
                }

                input ShippingInput {
                    weight: Int
                    size: Int
                }
                """,
                """
                type Product {
                    id: ID!
                    weight: Int
                    dimension: Dimension
                }

                type Dimension {
                    size: Int
                }
                """
            ],
            [
                """
                {
                    "message": "The @require directive on argument 'Product.shippingCost(input:)' in schema 'A' specifies an invalid field selection against the composed schema.",
                    "code": "REQUIRE_INVALID_FIELDS",
                    "severity": "Error",
                    "coordinate": "Product.shippingCost(input:)",
                    "member": "require",
                    "schema": "A",
                    "extensions": {
                        "errors": [
                            "The required path 'Product.weight' selects only fields that the requiring source schema 'A' serves.",
                            "The required path 'Product.dimension.size' selects only fields that the requiring source schema 'A' serves."
                        ]
                    }
                }
                """
            ]);
    }

    [Fact]
    public void Validate_Should_Succeed_When_IntermediateIsSharedAndOtherSchemaServesLeaf()
    {
        AssertValid(
        [
            """
            type Order {
                id: ID!
                customer: Customer
                price(discount: Int @require(field: "customer.discount")): Int
            }

            type Customer {
                id: ID!
            }
            """,
            """
            type Order {
                id: ID!
                customer: Customer
            }

            type Customer {
                id: ID!
                discount: Int
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_ReportOnlyServedPath_When_OtherPathTakesLeafFromOtherSchema()
    {
        AssertInvalid(
            [
                """
                type Product {
                    id: ID!
                    weight: Int
                    dimension: Dimension
                    shippingCost(
                        input: ShippingInput
                            @require(field: "{ weight: weight, size: dimension.size }")
                    ): Int
                }

                type Dimension {
                    id: ID!
                }

                input ShippingInput {
                    weight: Int
                    size: Int
                }
                """,
                """
                type Product {
                    id: ID!
                    dimension: Dimension
                }

                type Dimension {
                    id: ID!
                    size: Int
                }
                """
            ],
            [
                """
                {
                    "message": "The @require directive on argument 'Product.shippingCost(input:)' in schema 'A' specifies an invalid field selection against the composed schema.",
                    "code": "REQUIRE_INVALID_FIELDS",
                    "severity": "Error",
                    "coordinate": "Product.shippingCost(input:)",
                    "member": "require",
                    "schema": "A",
                    "extensions": {
                        "errors": [
                            "The required path 'Product.weight' selects only fields that the requiring source schema 'A' serves."
                        ]
                    }
                }
                """
            ]);
    }

    [Fact]
    public void Validate_Should_Succeed_When_InterfaceFieldIsExternalInImplementingTypeOfRequiringSchema()
    {
        AssertValid(
        [
            """
            type Order {
                id: ID!
                item: Item
                price(itemPrice: Int @require(field: "item.price")): Int
            }

            interface Item {
                id: ID!
                price: Int
            }

            type Book implements Item {
                id: ID!
                price: Int @external
            }
            """,
            """
            interface Item {
                id: ID!
                price: Int
            }

            type Book implements Item {
                id: ID!
                price: Int
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_ImplementingTypesOfRequiringSchemaServeInterfaceField()
    {
        AssertInvalid(
            [
                """
                type Order {
                    id: ID!
                    item: Item
                    price(itemPrice: Int @require(field: "item.price")): Int
                }

                interface Item {
                    id: ID!
                    price: Int
                }

                type Book implements Item {
                    id: ID!
                    price: Int
                }
                """,
                """
                interface Item {
                    id: ID!
                    price: Int
                }

                type Book implements Item {
                    id: ID!
                    price: Int
                }
                """
            ],
            [
                """
                {
                    "message": "The @require directive on argument 'Order.price(itemPrice:)' in schema 'A' specifies an invalid field selection against the composed schema.",
                    "code": "REQUIRE_INVALID_FIELDS",
                    "severity": "Error",
                    "coordinate": "Order.price(itemPrice:)",
                    "member": "require",
                    "schema": "A",
                    "extensions": {
                        "errors": [
                            "The required path 'Order.item.price' selects only fields that the requiring source schema 'A' serves."
                        ]
                    }
                }
                """
            ]);
    }

    [Fact]
    public void Validate_Should_ReportPathWithoutTypeCondition_When_TypeConditionedPathIsServed()
    {
        AssertInvalid(
            [
                """
                type Order {
                    id: ID!
                    item: Item
                    label(title: String @require(field: "item<Book>.title")): String
                }

                interface Item {
                    id: ID!
                }

                type Book implements Item {
                    id: ID!
                    title: String
                }
                """,
                """
                type Order {
                    id: ID!
                    item: Item
                }

                interface Item {
                    id: ID!
                }

                type Book implements Item {
                    id: ID!
                }
                """
            ],
            [
                """
                {
                    "message": "The @require directive on argument 'Order.label(title:)' in schema 'A' specifies an invalid field selection against the composed schema.",
                    "code": "REQUIRE_INVALID_FIELDS",
                    "severity": "Error",
                    "coordinate": "Order.label(title:)",
                    "member": "require",
                    "schema": "A",
                    "extensions": {
                        "errors": [
                            "The required path 'Order.item.title' selects only fields that the requiring source schema 'A' serves."
                        ]
                    }
                }
                """
            ]);
    }

    [Fact]
    public void Validate_Should_Succeed_When_TypeConditionedLeafIsServedByOtherSchema()
    {
        AssertValid(
        [
            """
            type Order {
                id: ID!
                item: Item
                label(title: String @require(field: "item<Book>.title")): String
            }

            interface Item {
                id: ID!
            }

            type Book implements Item {
                id: ID!
            }
            """,
            """
            interface Item {
                id: ID!
            }

            type Book implements Item {
                id: ID!
                title: String
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_RequiringSchemaServesFieldAboveTypeName()
    {
        AssertInvalid(
            [
                """
                type Post {
                    id: ID!
                    author: Author
                    summary(kind: String @require(field: "author.__typename")): String
                }

                type Author {
                    id: ID!
                }
                """,
                """
                type Author {
                    id: ID!
                    yearsOfExperience: Int
                }
                """
            ],
            [
                """
                {
                    "message": "The @require directive on argument 'Post.summary(kind:)' in schema 'A' specifies an invalid field selection against the composed schema.",
                    "code": "REQUIRE_INVALID_FIELDS",
                    "severity": "Error",
                    "coordinate": "Post.summary(kind:)",
                    "member": "require",
                    "schema": "A",
                    "extensions": {
                        "errors": [
                            "The field '__typename' does not exist on the type 'Author'.",
                            "The required path 'Post.author.__typename' selects only fields that the requiring source schema 'A' serves."
                        ]
                    }
                }
                """
            ]);
    }

    [Fact]
    public void Validate_Should_NotReportServedPath_When_FieldAboveTypeNameIsExternalInRequiringSchema()
    {
        AssertInvalid(
            [
                """
                type Post {
                    id: ID!
                    author: Author @external
                    summary(kind: String @require(field: "author.__typename")): String
                }

                type Author {
                    id: ID!
                }
                """,
                """
                type Post {
                    id: ID!
                    author: Author
                }

                type Author {
                    id: ID!
                }
                """
            ],
            [
                """
                {
                    "message": "The @require directive on argument 'Post.summary(kind:)' in schema 'A' specifies an invalid field selection against the composed schema.",
                    "code": "REQUIRE_INVALID_FIELDS",
                    "severity": "Error",
                    "coordinate": "Post.summary(kind:)",
                    "member": "require",
                    "schema": "A",
                    "extensions": {
                        "errors": [
                            "The field '__typename' does not exist on the type 'Author'."
                        ]
                    }
                }
                """
            ]);
    }

    [Fact]
    public void Validate_Should_ReportOnlyTypeNamePath_When_OtherSchemaServesSiblingLeaf()
    {
        AssertInvalid(
            [
                """
                type Post {
                    id: ID!
                    author: Author
                    summary(
                        author: AuthorInput
                            @require(
                                field: "{ kind: author.__typename, years: author.yearsOfExperience }")
                    ): String
                }

                type Author {
                    id: ID!
                }

                input AuthorInput {
                    kind: String
                    years: Int
                }
                """,
                """
                type Author {
                    id: ID!
                    yearsOfExperience: Int
                }
                """
            ],
            [
                """
                {
                    "message": "The @require directive on argument 'Post.summary(author:)' in schema 'A' specifies an invalid field selection against the composed schema.",
                    "code": "REQUIRE_INVALID_FIELDS",
                    "severity": "Error",
                    "coordinate": "Post.summary(author:)",
                    "member": "require",
                    "schema": "A",
                    "extensions": {
                        "errors": [
                            "The field '__typename' does not exist on the type 'Author'.",
                            "The required path 'Post.author.__typename' selects only fields that the requiring source schema 'A' serves."
                        ]
                    }
                }
                """
            ]);
    }

    [Fact]
    public void Validate_Should_ReportUnknownField_When_RequirementIsOnlyTypeName()
    {
        AssertInvalid(
            [
                """
                type Post {
                    id: ID!
                    summary(kind: String @require(field: "__typename")): String
                }
                """,
                """
                type Post {
                    id: ID!
                    title: String
                }
                """
            ],
            [
                """
                {
                    "message": "The @require directive on argument 'Post.summary(kind:)' in schema 'A' specifies an invalid field selection against the composed schema.",
                    "code": "REQUIRE_INVALID_FIELDS",
                    "severity": "Error",
                    "coordinate": "Post.summary(kind:)",
                    "member": "require",
                    "schema": "A",
                    "extensions": {
                        "errors": [
                            "The field '__typename' does not exist on the type 'Post'."
                        ]
                    }
                }
                """
            ]);
    }

    [Fact]
    public void Validate_Should_Succeed_When_FirstFieldOfPathIsInternalInRequiringSchema()
    {
        AssertValid(
        [
            """
            type Post {
                id: ID!
                author: Author @internal
                summary(years: Int @require(field: "author.yearsOfExperience")): String
            }

            type Author {
                id: ID!
                yearsOfExperience: Int @shareable
            }
            """,
            """
            type Post {
                id: ID!
                author: Author
            }

            type Author {
                id: ID!
                yearsOfExperience: Int @shareable
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Succeed_When_FirstFieldOfPathIsOverriddenByOtherSchema()
    {
        AssertValid(
        [
            """
            type Post {
                id: ID!
                author: Author
                summary(years: Int @require(field: "author.yearsOfExperience")): String
            }

            type Author {
                id: ID!
                yearsOfExperience: Int @shareable
            }
            """,
            """
            type Post {
                id: ID!
                author: Author @override(from: "A")
            }

            type Author {
                id: ID!
                yearsOfExperience: Int @shareable
            }
            """
        ]);
    }

    [Theory]
    [InlineData("a", "b")]
    [InlineData("A", "B")]
    [InlineData("orderService", "customerService")]
    public void Compose_Should_ReportRequiredPath_When_RequiringSchemaServesIt(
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
                    itemBySku(sku: String!): Item @lookup @internal
                }

                type Item @key(fields: "sku") {
                    sku: String!
                    weight: Int @shareable
                    shippingCost(weight: Int @require(field: "weight")): Float
                }
                """),
            new SourceSchemaText(
                otherSchemaName,
                """
                type Query {
                    items: [Item]
                    itemBySku(sku: String!): Item @lookup @internal
                }

                type Item @key(fields: "sku") {
                    sku: String!
                    weight: Int @shareable
                }
                """)
        ];

        // act
        var (result, log) = ComposeSourceSchemas(sourceSchemas);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.RequireInvalidFields, entry.Code);
        Assert.Equal(
            [
                "The required path 'Item.weight' selects only fields that the requiring source schema "
                + $"'{requiringSchemaName}' serves."
            ],
            (IEnumerable<string>)entry.Extensions["errors"]!);
    }

    [Theory]
    [InlineData("a", "b")]
    [InlineData("A", "B")]
    [InlineData("orderService", "customerService")]
    public void Compose_Should_Succeed_When_RequiredFieldIsExternalInRequiringSchema(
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
                    itemBySku(sku: String!): Item @lookup @internal
                }

                type Item @key(fields: "sku") {
                    sku: String!
                    weight: Int @external
                    shippingCost(weight: Int @require(field: "weight")): Float
                }
                """),
            new SourceSchemaText(
                otherSchemaName,
                """
                type Query {
                    items: [Item]
                    itemBySku(sku: String!): Item @lookup @internal
                }

                type Item @key(fields: "sku") {
                    sku: String!
                    weight: Int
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
    public void Compose_Should_ReportServedPath_When_RequiringSchemaServesIntermediateAndLeaf()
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
                    customer: Customer
                    price(discount: Int @require(field: "customer.discount")): Int
                }

                type Customer {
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

                type Order {
                    id: ID! @shareable
                }
                """)
        ];

        // act
        var (result, log) = ComposeSourceSchemas(sourceSchemas);

        // assert
        Assert.True(result.IsFailure);
        log.Select(e => e.ToString()).MatchInlineSnapshots(
        [
            """
            {
                "message": "The @require directive on argument 'Order.price(discount:)' in schema 'a' specifies an invalid field selection against the composed schema.",
                "code": "REQUIRE_INVALID_FIELDS",
                "severity": "Error",
                "coordinate": "Order.price(discount:)",
                "member": "require",
                "schema": "a",
                "extensions": {
                    "errors": [
                        "The required path 'Order.customer.discount' selects only fields that the requiring source schema 'a' serves."
                    ]
                }
            }
            """
        ]);
    }

    [Fact]
    public void Compose_Should_Succeed_When_RequiringSchemaServesIntermediateAndOtherSchemaServesLeaf()
    {
        // arrange
        SourceSchemaText[] sourceSchemas =
        [
            new SourceSchemaText(
                "a",
                """
                type Query {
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
                """),
            new SourceSchemaText(
                "b",
                """
                type Query {
                    orders: [Order]
                    customerById(id: ID!): Customer @lookup @internal
                }

                type Order {
                    id: ID! @shareable
                }

                type Customer {
                    id: ID! @shareable
                    discount: Int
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
    public void Compose_Should_ReportServedPath_When_IntermediateIsSharedAndRequiringSchemaServesLeaf()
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
                    customer: Customer @shareable
                    price(discount: Int @require(field: "customer.discount")): Int
                }

                type Customer {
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

                type Order {
                    id: ID! @shareable
                    customer: Customer @shareable
                }

                type Customer {
                    id: ID! @shareable
                }
                """)
        ];

        // act
        var (result, log) = ComposeSourceSchemas(sourceSchemas);

        // assert
        Assert.True(result.IsFailure);
        log.Select(e => e.ToString()).MatchInlineSnapshots(
        [
            """
            {
                "message": "The @require directive on argument 'Order.price(discount:)' in schema 'a' specifies an invalid field selection against the composed schema.",
                "code": "REQUIRE_INVALID_FIELDS",
                "severity": "Error",
                "coordinate": "Order.price(discount:)",
                "member": "require",
                "schema": "a",
                "extensions": {
                    "errors": [
                        "The required path 'Order.customer.discount' selects only fields that the requiring source schema 'a' serves."
                    ]
                }
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Succeed_When_ContextPathSelectsFieldServedByDeclaringSchema()
    {
        AssertValid(
        [
            """
            type User @context(name: "userContext") {
                id: ID!
                userCurrency: Currency!
            }

            type Currency {
                isoCode: String!
            }

            type Transaction {
                id: ID!
                amount(currency: String! @require(field: "$userContext.userCurrency.isoCode")): Int
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Succeed_When_ContextPathFieldNameMatchesFieldServedByRequiringSchema()
    {
        AssertValid(
        [
            """
            type User @context(name: "userContext") {
                id: ID!
                currency: String!
            }

            type Transaction {
                id: ID!
                currency: String
                amount(currency: String! @require(field: "$userContext.currency")): Int
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_ContextPathSelectsFieldMissingOnOneContextType()
    {
        AssertInvalid(
            [
                """
                type User @context(name: "account") {
                    id: ID!
                    locale: String
                }

                type Organization @context(name: "account") {
                    id: ID!
                    defaultLocale: String
                }

                type Transaction {
                    id: ID!
                    amount(locale: String @require(field: "$account.locale")): Int
                }
                """
            ],
            [
                """
                {
                    "message": "The @require directive on argument 'Transaction.amount(locale:)' in schema 'A' specifies an invalid field selection against the composed schema.",
                    "code": "REQUIRE_INVALID_FIELDS",
                    "severity": "Error",
                    "coordinate": "Transaction.amount(locale:)",
                    "member": "require",
                    "schema": "A",
                    "extensions": {
                        "errors": [
                            "The field 'locale' does not exist on the type 'Organization'."
                        ]
                    }
                }
                """
            ]);
    }

    [Fact]
    public void Validate_Should_Succeed_When_ContextPathsUseTypeConditionPerContextType()
    {
        AssertValid(
        [
            """
            type User @context(name: "account") {
                id: ID!
                locale: String
            }

            type Organization @context(name: "account") {
                id: ID!
                defaultLocale: String
            }

            type Transaction {
                id: ID!
                amount(
                    locale: String
                        @require(field: "$account<User>.locale | $account<Organization>.defaultLocale")
                ): Int
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_ContextTypeLacksFieldOfContextPath()
    {
        AssertInvalid(
            [
                """
                type User @context(name: "userContext") {
                    id: ID!
                }

                type Transaction {
                    id: ID!
                    amount(currency: String! @require(field: "$userContext.userCurrency")): Int
                }
                """
            ],
            [
                """
                {
                    "message": "The @require directive on argument 'Transaction.amount(currency:)' in schema 'A' specifies an invalid field selection against the composed schema.",
                    "code": "REQUIRE_INVALID_FIELDS",
                    "severity": "Error",
                    "coordinate": "Transaction.amount(currency:)",
                    "member": "require",
                    "schema": "A",
                    "extensions": {
                        "errors": [
                            "The field 'userCurrency' does not exist on the type 'User'."
                        ]
                    }
                }
                """
            ]);
    }
}
