namespace HotChocolate.Fusion.PreMergeValidationRules;

public sealed class ExternalArgumentTypeMismatchRuleTests : RuleTestBase
{
    protected override object Rule { get; } = new ExternalArgumentTypeMismatchRule();

    // Here, the @external field's "language" argument has the same type (Language) as the base
    // field, satisfying the rule.
    [Fact]
    public void Validate_ExternalArgumentTypeMatch_Succeeds()
    {
        AssertValid(
        [
            """
            # Source schema A
            type Product {
                name(language: Language): String
            }
            """,
            """
            # Source schema B
            type Product {
                name(language: Language): String @external
            }
            """
        ]);
    }

    // In this example, the @external field's "language" argument type does not match the base
    // field's language argument type (Language vs. String), violating the rule.
    [Fact]
    public void Validate_ExternalArgumentTypeMismatch_Fails()
    {
        AssertInvalid(
            [
                """
                # Source schema A
                type Product {
                    name(language: Language): String
                }
                """,
                """
                # Source schema B
                type Product {
                    name(language: String): String @external
                }
                """
            ],
            [
                """
                {
                    "message": "The argument 'language' on external field 'Product.name' in schema 'B' has a different type (String) than it does in schema 'A' (Language).",
                    "code": "EXTERNAL_ARGUMENT_TYPE_MISMATCH",
                    "severity": "Error",
                    "coordinate": "Product.name(language:)",
                    "member": "language",
                    "schema": "B",
                    "extensions": {}
                }
                """
            ]);
    }

    // Here, source schema B does not define the "language" argument. It is not compared with the
    // @external field, and the definition in source schema C is.
    [Fact]
    public void Validate_ExternalArgumentTypeMatchDefinitionWithoutArgument_Succeeds()
    {
        AssertValid(
        [
            $$"""
            # Source schema A
            type Crate {
                {{RepeatedFields.Expand("FIELD(language: String): String @external")}}
            }
            """,
            $$"""
            # Source schema B
            type Crate {
                {{RepeatedFields.Expand("FIELD: String @shareable")}}
            }
            """,
            $$"""
            # Source schema C
            type Crate {
                {{RepeatedFields.Expand("FIELD(language: String): String @shareable")}}
            }
            """
        ]);
    }

    // Here, the "language" argument of the @external field differs from the definition in source
    // schema C. Source schema B does not define the argument, so it is left out.
    [Fact]
    public void Validate_ExternalArgumentTypeMismatchDefinitionWithoutArgument_Fails()
    {
        AssertInvalid(
            [
                $$"""
                # Source schema A
                type Crate {
                    {{RepeatedFields.Expand("FIELD(language: Int): String @external")}}
                }
                """,
                $$"""
                # Source schema B
                type Crate {
                    {{RepeatedFields.Expand("FIELD: String @shareable")}}
                }
                """,
                $$"""
                # Source schema C
                type Crate {
                    {{RepeatedFields.Expand("FIELD(language: String): String @shareable")}}
                }
                """
            ],
            [
                .. RepeatedFields.Names.Select(
                    name => Entry(name, "language", "A", "Int", "C", "String"))
            ]);
    }

    // Here, two source schemas define the argument with the type that differs from the @external
    // field. The mismatch is reported once, against the first of them.
    [Fact]
    public void Validate_ExternalArgumentTypeMismatchSameTypeInSeveralDefinitions_ReportsFirstDefinition()
    {
        AssertInvalid(
            [
                $$"""
                # Source schema A
                type Crate {
                    {{RepeatedFields.Expand("FIELD(language: String!): String @external")}}
                }
                """,
                $$"""
                # Source schema B
                type Crate {
                    {{RepeatedFields.Expand("FIELD(language: String): String @shareable")}}
                }
                """,
                $$"""
                # Source schema C
                type Crate {
                    {{RepeatedFields.Expand("FIELD(language: String): String @shareable")}}
                }
                """
            ],
            [
                .. RepeatedFields.Names.Select(
                    name => Entry(name, "language", "A", "String!", "B", "String"))
            ]);
    }

    // Here, the argument of the @external field differs from the definitions in source schemas B
    // and C, which have different types. The mismatch is reported once per type, in the order of
    // the source schemas.
    [Fact]
    public void Validate_ExternalArgumentTypeMismatchDifferentTypesInSeveralDefinitions_Fails()
    {
        AssertInvalid(
            [
                """
                # Source schema A
                type Crate {
                    weight(unit: String!): Int @external
                }
                """,
                """
                # Source schema B
                type Crate {
                    weight(unit: String): Int @shareable
                }
                """,
                """
                # Source schema C
                type Crate {
                    weight(unit: Int): Int @shareable
                }
                """
            ],
            [
                Entry("weight", "unit", "A", "String!", "B", "String"),
                Entry("weight", "unit", "A", "String!", "C", "Int")
            ]);
    }

    // Here, the field is @external in source schemas A and B and the argument differs from the
    // definition in source schema C. The mismatches are reported in the order of the source
    // schemas.
    [Fact]
    public void Validate_ExternalArgumentTypeMismatchSeveralExternalDefinitions_Fails()
    {
        AssertInvalid(
            [
                $$"""
                # Source schema A
                type Crate {
                    {{RepeatedFields.Expand("FIELD(language: String): String @external")}}
                }
                """,
                $$"""
                # Source schema B
                type Crate {
                    {{RepeatedFields.Expand("FIELD(language: String): String @external")}}
                }
                """,
                $$"""
                # Source schema C
                type Crate {
                    {{RepeatedFields.Expand("FIELD(language: String!): String @shareable")}}
                }
                """
            ],
            [
                .. RepeatedFields.Names.SelectMany(name => new[]
                {
                    Entry(name, "language", "A", "String", "C", "String!"),
                    Entry(name, "language", "B", "String", "C", "String!")
                })
            ]);
    }

    // Here, several arguments of the @external field differ. The mismatches are reported in the
    // order in which the non-external definition declares the arguments.
    [Fact]
    public void Validate_ExternalArgumentTypeMismatchSeveralArguments_ReportsDeclarationOrder()
    {
        AssertInvalid(
            [
                """
                # Source schema A
                type Crate {
                    weight(a0: Int, a1: Int, a2: Int, a3: Int, a4: Int, a5: Int, a6: Int, a7: Int): Int @external
                }
                """,
                """
                # Source schema B
                type Crate {
                    weight(a0: Int!, a1: Int!, a2: Int!, a3: Int!, a4: Int!, a5: Int!, a6: Int!, a7: Int!): Int @shareable
                }
                """
            ],
            [
                .. Enumerable.Range(0, 8).Select(
                    i => Entry("weight", $"a{i}", "A", "Int", "B", "Int!"))
            ]);
    }

    private static string Entry(
        string field,
        string argument,
        string schema,
        string type,
        string otherSchema,
        string otherType)
    {
        return $$"""
            {
                "message": "The argument '{{argument}}' on external field 'Crate.{{field}}' in schema '{{schema}}' has a different type ({{type}}) than it does in schema '{{otherSchema}}' ({{otherType}}).",
                "code": "EXTERNAL_ARGUMENT_TYPE_MISMATCH",
                "severity": "Error",
                "coordinate": "Crate.{{field}}({{argument}}:)",
                "member": "{{argument}}",
                "schema": "{{schema}}",
                "extensions": {}
            }
            """;
    }
}
