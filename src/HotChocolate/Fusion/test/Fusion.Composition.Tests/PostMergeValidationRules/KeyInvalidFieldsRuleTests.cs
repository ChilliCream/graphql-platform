namespace HotChocolate.Fusion.PostMergeValidationRules;

public sealed class KeyInvalidFieldsRuleTests : RuleTestBase
{
    protected override object Rule { get; } = new KeyInvalidFieldsRule();

    // In this example, the "fields" argument of the @key directive is properly defined with valid
    // syntax and references existing fields.
    [Fact]
    public void Validate_KeyValidFields_Succeeds()
    {
        AssertValid(
        [
            """
            type Product @key(fields: "sku featuredItem { id }") {
                sku: String!
                featuredItem: Node!
            }

            interface Node {
                id: ID!
            }
            """
        ]);
    }

    // In this example, the "fields" argument references a field from another source schema.
    [Fact]
    public void Validate_KeyValidFieldsAcrossSchemas_Succeeds()
    {
        AssertValid(
        [
            """
            type Product @key(fields: "sku featuredItem { id }") {
                id: ID!
                sku: String!
            }
            """,
            """
            type Query {
                node(id: ID!): Node
            }

            type Product {
                featuredItem: Node!
            }

            interface Node {
                id: ID!
            }
            """
        ]);
    }

    // In this example, the "fields" argument of the @key directive references a field "id", which
    // does not exist on the "Product" type.
    [Fact]
    public void Validate_KeyInvalidFields_Fails()
    {
        AssertInvalid(
            [
                """
                type Product @key(fields: "id") {
                    sku: String!
                }
                """
            ],
            [
                """
                {
                    "message": "A @key directive on type 'Product' in schema 'A' specifies an invalid field selection against the composed schema.",
                    "resolution": "Add the missing fields to type 'Product' in schema 'A', or change the 'fields' argument of @key so that it selects fields that the type defines.",
                    "code": "KEY_INVALID_FIELDS",
                    "severity": "Error",
                    "coordinate": "Product",
                    "member": "key",
                    "schema": "A",
                    "extensions": {
                        "errors": [
                            "The field 'id' does not exist on the type 'Product'."
                        ]
                    }
                }
                """
            ]);
    }

    // Two errors.
    [Fact]
    public void Validate_KeyInvalidFieldsTwoErrors_Fails()
    {
        AssertInvalid(
            [
                """
                type Product @key(fields: "id name") {
                    sku: String!
                }
                """
            ],
            [
                """
                {
                    "message": "A @key directive on type 'Product' in schema 'A' specifies an invalid field selection against the composed schema.",
                    "resolution": "Add the missing fields to type 'Product' in schema 'A', or change the 'fields' argument of @key so that it selects fields that the type defines.",
                    "code": "KEY_INVALID_FIELDS",
                    "severity": "Error",
                    "coordinate": "Product",
                    "member": "key",
                    "schema": "A",
                    "extensions": {
                        "errors": [
                            "The field 'id' does not exist on the type 'Product'.",
                            "The field 'name' does not exist on the type 'Product'."
                        ]
                    }
                }
                """
            ]);
    }
}
