namespace HotChocolate.Fusion.PreMergeValidationRules;

public sealed class InputWithMissingRequiredFieldsRuleTests : RuleTestBase
{
    protected override object Rule { get; } = new InputWithMissingRequiredFieldsRule();

    // If all schemas define "BookFilter" with the required field "title", the rule is satisfied.
    [Fact]
    public void Validate_InputWithoutMissingRequiredFields_Succeeds()
    {
        AssertValid(
        [
            """
            # Schema A
            input BookFilter {
                title: String!
                author: String
            }
            """,
            """
            # Schema B
            input BookFilter {
                title: String!
                yearPublished: Int
            }
            """
        ]);
    }

    // Multiple required input fields.
    [Fact]
    public void Validate_InputWithoutMissingRequiredFieldsMultipleRequiredFields_Succeeds()
    {
        AssertValid(
        [
            """
            # Schema A
            input BookFilter {
                title: String!
                author: String!
            }
            """,
            """
            # Schema B
            input BookFilter {
                title: String!
                author: String!
                yearPublished: Int
            }
            """
        ]);
    }

    // If "title" is required in one source schema but missing in another, this violates the rule.
    // In this case, "title" is mandatory in "Schema A" but not defined in "Schema B", causing
    // inconsistency in required fields across schemas.
    [Fact]
    public void Validate_InputWithMissingRequiredFields_Fails()
    {
        AssertInvalid(
            [
                """
                # Schema A
                input BookFilter {
                    title: String!
                    author: String
                }
                """,
                """
                # Schema B
                input BookFilter {
                    author: String
                    yearPublished: Int
                }
                """
            ],
            [
                """
                {
                    "message": "The input type 'BookFilter' in schema 'B' must define the required field 'title'.",
                    "resolution": "Add the field 'title' to the input type 'BookFilter' in schema 'B', with the type that it has in the other source schemas.",
                    "code": "INPUT_WITH_MISSING_REQUIRED_FIELDS",
                    "severity": "Error",
                    "coordinate": "BookFilter",
                    "member": "BookFilter",
                    "schema": "B",
                    "extensions": {}
                }
                """
            ]);
    }

    // Multiple required input fields.
    [Fact]
    public void Validate_InputWithMissingRequiredFieldsMultipleRequiredFields_Fails()
    {
        AssertInvalid(
            [
                """
                # Schema A
                input BookFilter {
                    title: String!
                    yearPublished: Int
                }
                """,
                """
                # Schema B
                input BookFilter {
                    author: String!
                    yearPublished: Int
                }
                """
            ],
            [
                """
                {
                    "message": "The input type 'BookFilter' in schema 'A' must define the required field 'author'.",
                    "resolution": "Add the field 'author' to the input type 'BookFilter' in schema 'A', with the type that it has in the other source schemas.",
                    "code": "INPUT_WITH_MISSING_REQUIRED_FIELDS",
                    "severity": "Error",
                    "coordinate": "BookFilter",
                    "member": "BookFilter",
                    "schema": "A",
                    "extensions": {}
                }
                """,
                """
                {
                    "message": "The input type 'BookFilter' in schema 'B' must define the required field 'title'.",
                    "resolution": "Add the field 'title' to the input type 'BookFilter' in schema 'B', with the type that it has in the other source schemas.",
                    "code": "INPUT_WITH_MISSING_REQUIRED_FIELDS",
                    "severity": "Error",
                    "coordinate": "BookFilter",
                    "member": "BookFilter",
                    "schema": "B",
                    "extensions": {}
                }
                """
            ]);
    }
}
