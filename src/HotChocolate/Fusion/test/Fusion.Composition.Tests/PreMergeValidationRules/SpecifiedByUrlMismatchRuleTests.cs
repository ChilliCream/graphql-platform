namespace HotChocolate.Fusion.PreMergeValidationRules;

public sealed class SpecifiedByUrlMismatchRuleTests : RuleTestBase
{
    protected override object Rule { get; } = new SpecifiedByUrlMismatchRule();

    // All schemas have the same specified-by URL for the "Date" scalar type.
    [Fact]
    public void Validate_SpecifiedByUrlMatch_Succeeds()
    {
        AssertValid(
        [
            """
            # Schema A
            scalar Date @specifiedBy(url: "https://example.com/date-spec")
            """,
            """
            # Schema B
            scalar Date @specifiedBy(url: "https://example.com/date-spec")
            """
        ]);
    }

    // A non-URI specified-by value is valid SDL and must not crash the rule; identical values
    // across schemas are equal, so no mismatch is reported.
    [Fact]
    public void Validate_SpecifiedByNonUriUrl_Succeeds()
    {
        AssertValid(
        [
            """
            # Schema A
            scalar Date @specifiedBy(url: "anonymous-string")
            """,
            """
            # Schema B
            scalar Date @specifiedBy(url: "anonymous-string")
            """
        ]);
    }

    // The schemas have different specified-by URLs for the "Date" scalar type, which should trigger
    // warnings.
    [Fact]
    public void Validate_SpecifiedByUrlMismatch_Fails()
    {
        AssertInvalid(
            [
                """
                # Schema A
                scalar Date @specifiedBy(url: "https://example.com/date-spec-1")
                """,
                """
                # Schema B
                scalar Date @specifiedBy(url: "https://example.com/date-spec-2")
                """,
                """
                # Schema C
                scalar Date
                """
            ],
            [
                """
                {
                    "message": "The scalar type 'Date' has a different specified-by URL in schema 'A' (https://example.com/date-spec-1) than it does in schema 'B' (https://example.com/date-spec-2).",
                    "resolution": "Use the same @specifiedBy URL for the scalar type 'Date' in schema 'A' and in schema 'B'.",
                    "code": "SPECIFIED_BY_URL_MISMATCH",
                    "severity": "Warning",
                    "coordinate": "Date",
                    "member": "Date",
                    "schema": "A",
                    "extensions": {}
                }
                """,
                """
                {
                    "message": "The scalar type 'Date' has a different specified-by URL in schema 'B' (https://example.com/date-spec-2) than it does in schema 'C' (null).",
                    "resolution": "Use the same @specifiedBy URL for the scalar type 'Date' in schema 'B' and in schema 'C'.",
                    "code": "SPECIFIED_BY_URL_MISMATCH",
                    "severity": "Warning",
                    "coordinate": "Date",
                    "member": "Date",
                    "schema": "B",
                    "extensions": {}
                }
                """
            ]);
    }
}
