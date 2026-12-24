namespace HotChocolate.Fusion.PostMergeValidationRules;

public sealed class InvalidMergedGraphQLRuleTests : RuleTestBase
{
    protected override object Rule { get; } = new InvalidMergedGraphQLRule();

    // Both source schemas declare the scalar escape field of the OneOf Input Object, so the merged
    // Input Object can still be provided a finite value.
    [Fact]
    public void Validate_Should_Succeed_When_EscapeFieldIsShared()
    {
        AssertValid(
        [
            """
            input First @oneOf {
                second: Second
                escape: Int
            }

            input Second {
                first: First!
            }
            """,
            """
            input First @oneOf {
                second: Second
                escape: Int
            }

            input Second {
                first: First!
            }
            """
        ]);
    }

    // Each source schema declares a different scalar escape field. Neither field is shared, so the
    // merged OneOf Input Object keeps only the field that leads back to it.
    [Fact]
    public void Validate_Should_ReportUnbreakableCycle_When_EscapeFieldIsNotShared()
    {
        AssertInvalid(
            [
                """
                input First @oneOf {
                    second: Second
                    a: Int
                }

                input Second {
                    first: First!
                }
                """,
                """
                input First @oneOf {
                    second: Second
                    b: Int
                }

                input Second {
                    first: First!
                }
                """
            ],
            [
                """
                {
                    "message": "In the composed schema: Input Object 'First' cannot be provided a finite value because it references itself through fields: 'First.second', 'Second.first'.",
                    "resolution": "Make at least one field on the cycle through 'First' nullable or a list in every source schema that defines the field. A field that only some source schemas define is removed from the merged type and cannot break the cycle.",
                    "code": "INVALID_MERGED_GRAPHQL",
                    "severity": "Error",
                    "coordinate": "First",
                    "member": "First",
                    "schema": "default",
                    "extensions": {
                        "schemaValidation": {
                            "code": "HCV0018",
                            "rfc": "https://github.com/graphql/graphql-spec/pull/1211"
                        },
                        "specifiedBy": "https://graphql.github.io/graphql-federation-spec/draft/#sec-Invalid-Merged-GraphQL"
                    }
                }
                """
            ]);
    }

    // The first source schema marks the only scalar escape field as inaccessible, so clients
    // cannot provide it.
    [Fact]
    public void Validate_Should_ReportUnbreakableCycle_When_EscapeFieldIsInaccessible()
    {
        AssertInvalid(
            [
                """
                input First @oneOf {
                    second: Second
                    escape: Int @inaccessible
                }

                input Second {
                    first: First!
                }
                """,
                """
                input First @oneOf {
                    second: Second
                    escape: Int
                }

                input Second {
                    first: First!
                }
                """
            ],
            [
                """
                {
                    "message": "In the composed schema: Input Object 'First' cannot be provided a finite value because it references itself through fields: 'First.second', 'Second.first'.",
                    "resolution": "Make at least one field on the cycle through 'First' nullable or a list in every source schema that defines the field. A field that only some source schemas define is removed from the merged type and cannot break the cycle.",
                    "code": "INVALID_MERGED_GRAPHQL",
                    "severity": "Error",
                    "coordinate": "First",
                    "member": "First",
                    "schema": "default",
                    "extensions": {
                        "schemaValidation": {
                            "code": "HCV0018",
                            "rfc": "https://github.com/graphql/graphql-spec/pull/1211"
                        },
                        "specifiedBy": "https://graphql.github.io/graphql-federation-spec/draft/#sec-Invalid-Merged-GraphQL"
                    }
                }
                """
            ]);
    }

    // Each source schema makes a different field of the cycle non-null. Merging takes the most
    // restrictive type of each field, so both fields of the merged cycle are non-null.
    [Fact]
    public void Validate_Should_ReportUnbreakableCycle_When_MergedFieldsBecomeNonNull()
    {
        AssertInvalid(
            [
                """
                input X {
                    y: Y
                }

                input Y {
                    x: X!
                }
                """,
                """
                input X {
                    y: Y!
                }

                input Y {
                    x: X
                }
                """
            ],
            [
                """
                {
                    "message": "In the composed schema: Input Object 'X' cannot be provided a finite value because it references itself through fields: 'X.y', 'Y.x'.",
                    "resolution": "Make at least one field on the cycle through 'X' nullable or a list in every source schema that defines the field. A field that only some source schemas define is removed from the merged type and cannot break the cycle.",
                    "code": "INVALID_MERGED_GRAPHQL",
                    "severity": "Error",
                    "coordinate": "X",
                    "member": "X",
                    "schema": "default",
                    "extensions": {
                        "schemaValidation": {
                            "code": "HCV0018",
                            "rfc": "https://github.com/graphql/graphql-spec/pull/1211"
                        },
                        "specifiedBy": "https://graphql.github.io/graphql-federation-spec/draft/#sec-Invalid-Merged-GraphQL"
                    }
                }
                """
            ]);
    }

    // The members of the inaccessible Input Objects form a cycle that clients never see.
    [Fact]
    public void Validate_Should_Succeed_When_CycleRunsThroughInaccessibleInputObjects()
    {
        AssertValid(
        [
            """
            input X @inaccessible {
                y: Y
            }

            input Y @inaccessible {
                x: X!
            }
            """,
            """
            input X {
                y: Y!
            }

            input Y {
                x: X
            }
            """
        ]);
    }

    // Each source schema declares the default value of a different field. Merging keeps both
    // default values, and together they form a cycle.
    [Fact]
    public void Validate_Should_ReportDefaultValueCycle_When_DefaultValuesComeFromDifferentSchemas()
    {
        AssertInvalid(
            [
                """
                input X {
                    y: Y = {}
                }

                input Y {
                    x: X
                }
                """,
                """
                input X {
                    y: Y
                }

                input Y {
                    x: X = {}
                }
                """
            ],
            [
                """
                {
                    "message": "In the composed schema: Invalid circular reference. The default value of Input Object field 'X.y' references itself via the default values of: 'Y.x'.",
                    "resolution": "Remove or change the default value of 'X.y' in the source schema that declares it, so that the default values on the cycle no longer reference each other.",
                    "code": "INVALID_MERGED_GRAPHQL",
                    "severity": "Error",
                    "coordinate": "X.y",
                    "member": "y",
                    "schema": "default",
                    "extensions": {
                        "schemaValidation": {
                            "code": "HCV0019",
                            "specifiedBy": "https://spec.graphql.org/September2025/#sec-Input-Objects.Type-Validation"
                        },
                        "specifiedBy": "https://graphql.github.io/graphql-federation-spec/draft/#sec-Invalid-Merged-GraphQL"
                    }
                }
                """
            ]);
    }

    // The default values form a cycle only through a field that clients cannot provide.
    [Fact]
    public void Validate_Should_Succeed_When_DefaultValueCycleRunsThroughInaccessibleField()
    {
        AssertValid(
        [
            """
            input X {
                y: Y = {}
            }

            input Y {
                x: X @inaccessible
            }
            """,
            """
            input X {
                y: Y
            }

            input Y {
                x: X = {}
            }
            """
        ]);
    }

    // The first source schema declares a null default value for a field that the second source
    // schema makes non-null.
    [Fact]
    public void Validate_Should_ReportInvalidDefaultValue_When_NullDefaultValueMeetsNonNullType()
    {
        AssertInvalid(
            [
                """
                input Filter {
                    limit: Int = null
                }
                """,
                """
                input Filter {
                    limit: Int!
                }
                """
            ],
            [
                """
                {
                    "message": "In the composed schema: The default value of input field 'Filter.limit' is not compatible with the type 'Int!'.",
                    "resolution": "Change the default value of 'Filter.limit' in the source schemas so that it is a valid value of the merged type and names only input fields that are accessible in the composed schema.",
                    "code": "INVALID_MERGED_GRAPHQL",
                    "severity": "Error",
                    "coordinate": "Filter.limit",
                    "member": "limit",
                    "schema": "default",
                    "extensions": {
                        "schemaValidation": {
                            "code": "HCV0029",
                            "specifiedBy": "https://spec.graphql.org/September2025/#sec-Input-Objects.Type-Validation"
                        },
                        "specifiedBy": "https://graphql.github.io/graphql-federation-spec/draft/#sec-Invalid-Merged-GraphQL"
                    }
                }
                """
            ]);
    }

    // The merged default value does not match the merged type of a field on an inaccessible Input
    // Object.
    [Fact]
    public void Validate_Should_Succeed_When_InvalidDefaultValueIsOnInaccessibleInputObject()
    {
        AssertValid(
        [
            """
            input Filter @inaccessible {
                limit: Int = null
            }
            """,
            """
            input Filter {
                limit: Int!
            }
            """
        ]);
    }

    // The default value names an input field that the first source schema marks as inaccessible,
    // so clients cannot see the field it names.
    [Fact]
    public void Validate_Should_ReportInvalidDefaultValue_When_DefaultValueNamesInaccessibleField()
    {
        AssertInvalid(
            [
                """
                type Query {
                    products(filter: Filter = { secret: 1 }): [String]
                }

                input Filter {
                    limit: Int
                    secret: Int @inaccessible
                }
                """,
                """
                input Filter {
                    limit: Int
                    secret: Int
                }
                """
            ],
            [
                """
                {
                    "message": "In the composed schema: The default value of argument 'Query.products(filter:)' specifies the unknown input field 'secret'.",
                    "resolution": "Change the default value of 'Query.products(filter:)' in the source schemas so that it is a valid value of the merged type and names only input fields that are accessible in the composed schema.",
                    "code": "INVALID_MERGED_GRAPHQL",
                    "severity": "Error",
                    "coordinate": "Query.products(filter:)",
                    "member": "filter",
                    "schema": "default",
                    "extensions": {
                        "schemaValidation": {
                            "code": "HCV0028",
                            "specifiedBy": "https://spec.graphql.org/September2025/#sec-Objects.Type-Validation"
                        },
                        "specifiedBy": "https://graphql.github.io/graphql-federation-spec/draft/#sec-Invalid-Merged-GraphQL"
                    }
                }
                """
            ]);
    }

    // The first source schema deprecates a nullable input field that the second source schema
    // makes required.
    [Fact]
    public void Validate_Should_ReportInvalidDeprecation_When_DeprecatedInputFieldBecomesRequired()
    {
        AssertInvalid(
            [
                """
                input Filter {
                    limit: Int @deprecated(reason: "Use first.")
                }
                """,
                """
                input Filter {
                    limit: Int!
                }
                """
            ],
            [
                """
                {
                    "message": "In the composed schema: The required Input Object field 'Filter.limit' cannot be deprecated.",
                    "resolution": "Remove @deprecated from 'Filter.limit', or make it nullable or give it a default value in every source schema that defines it.",
                    "code": "INVALID_MERGED_GRAPHQL",
                    "severity": "Error",
                    "coordinate": "Filter.limit",
                    "member": "limit",
                    "schema": "default",
                    "extensions": {
                        "schemaValidation": {
                            "code": "HCV0004",
                            "specifiedBy": "https://spec.graphql.org/September2025/#sec-Input-Objects.Type-Validation"
                        },
                        "specifiedBy": "https://graphql.github.io/graphql-federation-spec/draft/#sec-Invalid-Merged-GraphQL"
                    }
                }
                """
            ]);
    }

    // The first source schema deprecates a nullable argument that the second source schema makes
    // required.
    [Fact]
    public void Validate_Should_ReportInvalidDeprecation_When_DeprecatedArgumentBecomesRequired()
    {
        AssertInvalid(
            [
                """
                type Product {
                    reviews(limit: Int @deprecated(reason: "Use first.")): [String] @shareable
                }
                """,
                """
                type Product {
                    reviews(limit: Int!): [String] @shareable
                }
                """
            ],
            [
                """
                {
                    "message": "In the composed schema: The required argument 'Product.reviews(limit:)' cannot be deprecated.",
                    "resolution": "Remove @deprecated from 'Product.reviews(limit:)', or make it nullable or give it a default value in every source schema that defines it.",
                    "code": "INVALID_MERGED_GRAPHQL",
                    "severity": "Error",
                    "coordinate": "Product.reviews(limit:)",
                    "member": "limit",
                    "schema": "default",
                    "extensions": {
                        "schemaValidation": {
                            "code": "HCV0003",
                            "specifiedBy": "https://spec.graphql.org/September2025/#sec-Objects.Type-Validation"
                        },
                        "specifiedBy": "https://graphql.github.io/graphql-federation-spec/draft/#sec-Invalid-Merged-GraphQL"
                    }
                }
                """
            ]);
    }

    // A deprecated argument that merging makes required belongs to a field that is inaccessible.
    [Fact]
    public void Validate_Should_Succeed_When_DeprecatedRequiredArgumentIsOnInaccessibleField()
    {
        AssertValid(
        [
            """
            type Product {
                reviews(limit: Int @deprecated(reason: "Use first.")): [String]
                    @shareable
                    @inaccessible
            }
            """,
            """
            type Product {
                reviews(limit: Int!): [String] @shareable
            }
            """
        ]);
    }

    // A deprecated argument that merging makes required belongs to a field of an inaccessible
    // object type.
    [Fact]
    public void Validate_Should_Succeed_When_DeprecatedRequiredArgumentIsOnInaccessibleType()
    {
        AssertValid(
        [
            """
            type Product @inaccessible {
                reviews(limit: Int @deprecated(reason: "Use first.")): [String] @shareable
            }
            """,
            """
            type Product {
                reviews(limit: Int!): [String] @shareable
            }
            """
        ]);
    }
}
