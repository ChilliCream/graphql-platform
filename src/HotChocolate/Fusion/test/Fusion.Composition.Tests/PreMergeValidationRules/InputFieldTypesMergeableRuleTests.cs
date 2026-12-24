using HotChocolate.Fusion.Logging;
using static HotChocolate.Fusion.CompositionTestHelper;

namespace HotChocolate.Fusion.PreMergeValidationRules;

public sealed class InputFieldTypesMergeableRuleTests : RuleTestBase
{
    protected override object Rule { get; } = new InputFieldTypesMergeableRule();

    // In this example, the field "name" in "AuthorInput" has compatible types across source
    // schemas, making them mergeable.
    [Fact]
    public void Validate_InputFieldTypesMergeable_Succeeds()
    {
        AssertValid(
        [
            """
            input AuthorInput {
                name: String!
            }
            """,
            """
            input AuthorInput {
                name: String
            }
            """
        ]);
    }

    // The following example shows that fields are mergeable if they have different nullability but
    // the named type is the same and the list structure is the same.
    [Fact]
    public void Validate_InputFieldTypesMergeableDifferentNullability_Succeeds()
    {
        AssertValid(
        [
            """
            input AuthorInput {
                tags: [String!]
            }
            """,
            """
            input AuthorInput {
                tags: [String]!
            }
            """,
            """
            input AuthorInput {
                tags: [String]
            }
            """
        ]);
    }

    // Multiple input fields.
    [Fact]
    public void Validate_InputFieldTypesMergeableMultipleInputFields_Succeeds()
    {
        AssertValid(
        [
            """
            input AuthorInput {
                name: String!
                tags: [String!]
                birthdate: DateTime
            }
            """,
            """
            input AuthorInput {
                name: String
                tags: [String]!
                birthdate: DateTime!
            }
            """
        ]);
    }

    // In this example, the field "birthdate" on "AuthorInput" is not mergeable as the field has
    // different named types ("String" and "DateTime") across source schemas.
    [Fact]
    public void Validate_InputFieldTypesNotMergeableDifferentNamedTypes_Fails()
    {
        AssertInvalid(
            [
                """
                input AuthorInput {
                    birthdate: String!
                }
                """,
                """
                input AuthorInput {
                    birthdate: DateTime!
                }
                """
            ],
            [
                """
                {
                    "message": "The input field 'AuthorInput.birthdate' has a different type shape in schema 'A' than it does in schema 'B'.",
                    "resolution": "Change the type of the input field 'AuthorInput.birthdate' in schema 'A' ('String!') or in schema 'B' ('DateTime!') so that both source schemas declare the same type.",
                    "code": "INPUT_FIELD_TYPES_NOT_MERGEABLE",
                    "severity": "Error",
                    "coordinate": "AuthorInput.birthdate",
                    "member": "birthdate",
                    "schema": "A",
                    "extensions": {}
                }
                """
            ]);
    }

    // List versus non-list.
    [Fact]
    public void Validate_InputFieldTypesNotMergeableListVsNonList_Fails()
    {
        AssertInvalid(
            [
                """
                input AuthorInput {
                    birthdate: String!
                }
                """,
                """
                input AuthorInput {
                    birthdate: [String!]
                }
                """
            ],
            [
                """
                {
                    "message": "The input field 'AuthorInput.birthdate' has a different type shape in schema 'A' than it does in schema 'B'.",
                    "resolution": "Change the type of the input field 'AuthorInput.birthdate' in schema 'A' ('String!') or in schema 'B' ('[String!]') so that both source schemas declare the same type.",
                    "code": "INPUT_FIELD_TYPES_NOT_MERGEABLE",
                    "severity": "Error",
                    "coordinate": "AuthorInput.birthdate",
                    "member": "birthdate",
                    "schema": "A",
                    "extensions": {}
                }
                """
            ]);
    }

    [Fact]
    public void Validate_Should_NameBothTypes_When_InputFieldTypesAreNotMergeable()
    {
        // arrange
        var schemas = CreateSchemaDefinitions(
        [
            """
            input AuthorInput {
                birthdate: [String!]
            }
            """,
            """
            input AuthorInput {
                birthdate: Int
            }
            """
        ]);
        var log = new CompositionLog();
        var validator = new PreMergeValidator(schemas, [Rule], log);

        // act
        validator.Validate();

        // assert
        var entry = Assert.Single(log);
        Assert.Equal(
            "Change the type of the input field 'AuthorInput.birthdate' in schema 'A' "
            + "('[String!]') or in schema 'B' ('Int') so that both source schemas declare the same type.",
            entry.Resolution);
    }

    [Fact]
    public void Validate_Should_NameBothKinds_When_InputFieldTypeKindsDiffer()
    {
        AssertInvalid(
            [
                """
                input AuthorInput {
                    tag: Tag
                }

                enum Tag {
                    VALUE
                }
                """,
                """
                input AuthorInput {
                    tag: Tag
                }

                scalar Tag
                """
            ],
            [
                """
                {
                    "message": "The input field 'AuthorInput.tag' has a different type shape in schema 'A' than it does in schema 'B'.",
                    "resolution": "'AuthorInput.tag' has the type 'Tag' in both source schemas, but 'Tag' has a different kind in schema 'A' ('Enum') than it does in schema 'B' ('Scalar'). Define 'Tag' with the same kind in both source schemas, or rename the type in one of them.",
                    "code": "INPUT_FIELD_TYPES_NOT_MERGEABLE",
                    "severity": "Error",
                    "coordinate": "AuthorInput.tag",
                    "member": "tag",
                    "schema": "A",
                    "extensions": {}
                }
                """
            ]);
    }
}
