namespace HotChocolate.Fusion.PreMergeValidationRules;

public sealed class ExternalTypeMismatchRuleTests : RuleTestBase
{
    protected override object Rule { get; } = new ExternalTypeMismatchRule();

    // Here, the @external field "name" has the same return type (String) as the base field
    // definition, satisfying the rule.
    [Fact]
    public void Validate_ExternalTypeMatch_Succeeds()
    {
        AssertValid(
        [
            """
            # Source schema A
            type Product {
                name: String
            }
            """,
            """
            # Source schema B
            type Product {
                name: String @external
            }
            """
        ]);
    }

    // In this example, the @external field "name" has a return type of "ProductName" that doesn't
    // match the base field's return type "String", violating the rule.
    [Fact]
    public void Validate_ExternalTypeMismatch_Fails()
    {
        AssertInvalid(
            [
                """
                # Source schema A
                type Product {
                    name: String
                }
                """,
                """
                # Source schema B
                type Product {
                    name: ProductName @external
                }
                """
            ],
            [
                """
                {
                    "message": "The external field 'Product.name' in schema 'B' has a different type (ProductName) than it does in schema 'A' (String).",
                    "code": "EXTERNAL_TYPE_MISMATCH",
                    "severity": "Error",
                    "coordinate": "Product.name",
                    "member": "name",
                    "schema": "B",
                    "extensions": {}
                }
                """
            ]);
    }

    // Here, the @external field in source schema A has a different type than the field in source
    // schema C, but the same type as the field in source schema B. Every external field is
    // reported against source schema C, whichever definition is looked at first.
    [Fact]
    public void Validate_ExternalTypeMismatchWithOneOfSeveralDefinitions_Fails()
    {
        AssertInvalid(
            [
                $$"""
                # Source schema A
                type Crate {
                    sku: String!
                    {{RepeatedFields.Expand("FIELD: Int! @external")}}
                }
                """,
                $$"""
                # Source schema B
                type Crate {
                    sku: String!
                    {{RepeatedFields.Expand("FIELD: Int! @shareable")}}
                }
                """,
                $$"""
                # Source schema C
                type Crate {
                    sku: String!
                    {{RepeatedFields.Expand("FIELD: Int @shareable")}}
                }
                """
            ],
            [.. RepeatedFields.Names.Select(name => Entry(name, "A", "Int!", "C", "Int"))]);
    }

    // The same as above with the two definitions in the other order.
    [Fact]
    public void Validate_ExternalTypeMismatchWithOneOfSeveralDefinitionsReordered_Fails()
    {
        AssertInvalid(
            [
                $$"""
                # Source schema A
                type Crate {
                    sku: String!
                    {{RepeatedFields.Expand("FIELD: Int! @external")}}
                }
                """,
                $$"""
                # Source schema B
                type Crate {
                    sku: String!
                    {{RepeatedFields.Expand("FIELD: Int @shareable")}}
                }
                """,
                $$"""
                # Source schema C
                type Crate {
                    sku: String!
                    {{RepeatedFields.Expand("FIELD: Int! @shareable")}}
                }
                """
            ],
            [.. RepeatedFields.Names.Select(name => Entry(name, "A", "Int!", "B", "Int"))]);
    }

    // Here, two source schemas define the field with the type that differs from the @external
    // field. The mismatch is reported once, against the first of them.
    [Fact]
    public void Validate_ExternalTypeMismatchSameTypeInSeveralDefinitions_ReportsFirstDefinition()
    {
        AssertInvalid(
            [
                $$"""
                # Source schema A
                type Crate {
                    sku: String!
                    {{RepeatedFields.Expand("FIELD: Int! @external")}}
                }
                """,
                $$"""
                # Source schema B
                type Crate {
                    sku: String!
                    {{RepeatedFields.Expand("FIELD: Int @shareable")}}
                }
                """,
                $$"""
                # Source schema C
                type Crate {
                    sku: String!
                    {{RepeatedFields.Expand("FIELD: Int @shareable")}}
                }
                """
            ],
            [.. RepeatedFields.Names.Select(name => Entry(name, "A", "Int!", "B", "Int"))]);
    }

    // Here, the @external field differs from the definitions in source schemas B and C, which have
    // different types. The mismatch is reported once per type, in the order of the source schemas.
    [Fact]
    public void Validate_ExternalTypeMismatchDifferentTypesInSeveralDefinitions_Fails()
    {
        AssertInvalid(
            [
                """
                # Source schema A
                type Crate {
                    weight: Int! @external
                }
                """,
                """
                # Source schema B
                type Crate {
                    weight: Int @shareable
                }
                """,
                """
                # Source schema C
                type Crate {
                    weight: String @shareable
                }
                """
            ],
            [
                Entry("weight", "A", "Int!", "B", "Int"),
                Entry("weight", "A", "Int!", "C", "String")
            ]);
    }

    // Here, the field is @external in source schemas A and B and differs from the definition in
    // source schema C. The mismatches are reported in the order of the source schemas.
    [Fact]
    public void Validate_ExternalTypeMismatchSeveralExternalDefinitions_Fails()
    {
        AssertInvalid(
            [
                $$"""
                # Source schema A
                type Crate {
                    sku: String!
                    {{RepeatedFields.Expand("FIELD: Int @external")}}
                }
                """,
                $$"""
                # Source schema B
                type Crate {
                    sku: String!
                    {{RepeatedFields.Expand("FIELD: Int @external")}}
                }
                """,
                $$"""
                # Source schema C
                type Crate {
                    sku: String!
                    {{RepeatedFields.Expand("FIELD: Int! @shareable")}}
                }
                """
            ],
            [
                .. RepeatedFields.Names.SelectMany(name => new[]
                {
                    Entry(name, "A", "Int", "C", "Int!"),
                    Entry(name, "B", "Int", "C", "Int!")
                })
            ]);
    }

    // Here, the @external field has the type of every definition that is not external.
    [Fact]
    public void Validate_ExternalTypeMatchSeveralDefinitions_Succeeds()
    {
        AssertValid(
        [
            $$"""
            # Source schema A
            type Crate {
                sku: String!
                {{RepeatedFields.Expand("FIELD: Int! @external")}}
            }
            """,
            $$"""
            # Source schema B
            type Crate {
                sku: String!
                {{RepeatedFields.Expand("FIELD: Int! @shareable")}}
            }
            """,
            $$"""
            # Source schema C
            type Crate {
                sku: String!
                {{RepeatedFields.Expand("FIELD: Int! @shareable")}}
            }
            """
        ]);
    }

    private static string Entry(
        string field,
        string schema,
        string type,
        string otherSchema,
        string otherType)
    {
        return $$"""
            {
                "message": "The external field 'Crate.{{field}}' in schema '{{schema}}' has a different type ({{type}}) than it does in schema '{{otherSchema}}' ({{otherType}}).",
                "code": "EXTERNAL_TYPE_MISMATCH",
                "severity": "Error",
                "coordinate": "Crate.{{field}}",
                "member": "{{field}}",
                "schema": "{{schema}}",
                "extensions": {}
            }
            """;
    }
}
