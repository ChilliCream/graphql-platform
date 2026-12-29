namespace HotChocolate.Fusion.SourceSchemaValidationRules;

public sealed class IsInvalidSyntaxRuleTests : RuleTestBase
{
    protected override object Rule { get; } = new IsInvalidSyntaxRule();

    // In the following example, the @is directive’s "field" argument is a valid FieldSelectionMap
    // and satisfies the rule.
    [Fact]
    public void Validate_IsValidSyntax_Succeeds()
    {
        AssertValid(
        [
            """
            type Query {
                product(id: ID! @is(field: "id")): Product @lookup
            }

            type Product {
                id: ID!
                name: String
            }
            """
        ]);
    }

    // In the following example, the @is directive’s "field" argument has invalid syntax because it
    // is missing a closing brace.
    [Fact]
    public void Validate_IsInvalidSyntax_Fails()
    {
        AssertInvalid(
            [
                """
                type Query {
                    product(id: ID! @is(field: "{ id ")): Product @lookup
                }

                type Product {
                    id: ID!
                    name: String
                }
                """
            ],
            [
                """
                {
                    "message": "The @is directive on argument 'Query.product(id:)' in schema 'A' contains invalid syntax in the 'field' argument.",
                    "resolution": "Rewrite the 'field' argument of @is on 'Query.product(id:)' in schema 'A' as a valid field selection map, for example '@is(field: \"id\")'.",
                    "code": "IS_INVALID_SYNTAX",
                    "severity": "Error",
                    "coordinate": "Query.product(id:)",
                    "member": "is",
                    "schema": "A",
                    "extensions": {}
                }
                """
            ]);
    }

    [Theory]
    [InlineData("id->first()")]
    [InlineData("id->first()->last()")]
    [InlineData("id->filter(x => x->eq(x))")]
    [InlineData("id ?? fallback")]
    [InlineData("$(42)")]
    [InlineData("{ value: id->first() }")]
    [InlineData("{ value: id->first()->last() }")]
    [InlineData("{ value: id->filter(x => x->eq(x)) }")]
    [InlineData("{ value: id ?? fallback }")]
    [InlineData("{ value: $(42) }")]
    public void Validate_Should_ReportInvalidSyntax_When_MappingUsesExtendedSyntax(string mapping)
    {
        AssertInvalid(
            [
                $$"""
                type Query {
                    product(id: ID! @is(field: "{{mapping}}")): Product @lookup
                }

                type Product {
                    id: ID!
                }
                """
            ],
            [
                """
                {
                    "message": "The @is directive on argument 'Query.product(id:)' in schema 'A' contains invalid syntax in the 'field' argument.",
                    "resolution": "Rewrite the 'field' argument of @is on 'Query.product(id:)' in schema 'A' as a valid field selection map, for example '@is(field: \"id\")'.",
                    "code": "IS_INVALID_SYNTAX",
                    "severity": "Error",
                    "coordinate": "Query.product(id:)",
                    "member": "is",
                    "schema": "A",
                    "extensions": {}
                }
                """
            ]);
    }
}
