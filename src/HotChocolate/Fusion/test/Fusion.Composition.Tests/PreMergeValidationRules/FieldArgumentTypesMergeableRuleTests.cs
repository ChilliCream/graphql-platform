using HotChocolate.Fusion.Logging;
using static HotChocolate.Fusion.CompositionTestHelper;

namespace HotChocolate.Fusion.PreMergeValidationRules;

public sealed class FieldArgumentTypesMergeableRuleTests : RuleTestBase
{
    protected override object Rule { get; } = new FieldArgumentTypesMergeableRule();

    // Arguments with the same type are mergeable.
    [Fact]
    public void Validate_FieldArgumentTypesMergeableSameType_Succeeds()
    {
        AssertValid(
        [
            """
            type User {
                field(argument: String): String
            }
            """,
            """
            type User {
                field(argument: String): String
            }
            """
        ]);
    }

    // Arguments that differ on nullability of an argument type are mergeable.
    [Fact]
    public void Validate_FieldArgumentTypesMergeableDifferentNullability_Succeeds()
    {
        AssertValid(
        [
            """
            type User {
                field(argument: String!): String
            }
            """,
            """
            type User {
                field(argument: String): String
            }
            """
        ]);
    }

    // Arguments that differ on nullability of an argument list type are mergeable.
    [Fact]
    public void Validate_FieldArgumentTypesMergeableDifferentNullabilityListTypes_Succeeds()
    {
        AssertValid(
        [
            """
            type User {
                field(argument: [String!]): String
            }
            """,
            """
            type User {
                field(argument: [String]!): String
            }
            """,
            """
            type User {
                field(argument: [String]): String
            }
            """
        ]);
    }

    // The "User" type is inaccessible in schema B, so the argument will not be merged.
    [Fact]
    public void Validate_FieldArgumentTypesMergeableOneTypeInaccessible_Succeeds()
    {
        AssertValid(
        [
            """
            type User {
                field(argument: String!): String
            }
            """,
            """
            type User @inaccessible {
                field(argument: DateTime): String
            }
            """
        ]);
    }

    // The "User" type is internal in schema B, so the argument will not be merged.
    [Fact]
    public void Validate_FieldArgumentTypesMergeableOneTypeInternal_Succeeds()
    {
        AssertValid(
        [
            """
            type User {
                field(argument: String!): String
            }
            """,
            """
            type User @internal {
                field(argument: DateTime): String
            }
            """
        ]);
    }

    // The "field" field is inaccessible in schema B, so the argument will not be merged.
    [Fact]
    public void Validate_FieldArgumentTypesMergeableOneFieldInaccessible_Succeeds()
    {
        AssertValid(
        [
            """
            type User {
                field(argument: String!): String
            }
            """,
            """
            type User {
                field(argument: DateTime): String @inaccessible
            }
            """
        ]);
    }

    // The "field" field is internal in schema B, so the argument will not be merged.
    [Fact]
    public void Validate_FieldArgumentTypesMergeableOneFieldInternal_Succeeds()
    {
        AssertValid(
        [
            """
            type User {
                field(argument: String!): String
            }
            """,
            """
            type User {
                field(argument: DateTime): String @internal
            }
            """
        ]);
    }

    // Arguments are not mergeable if the named types are different in kind or name.
    [Fact]
    public void Validate_FieldArgumentTypesNotMergeableDifferentTypes_Fails()
    {
        AssertInvalid(
            [
                """
                type User {
                    field(argument: String!): String
                }
                """,
                """
                type User {
                    field(argument: DateTime): String
                }
                """
            ],
            [
                """
                {
                    "message": "The argument 'User.field(argument:)' has a different type shape in schema 'A' than it does in schema 'B'.",
                    "resolution": "Change the type of the argument 'User.field(argument:)' in schema 'A' ('String!') or in schema 'B' ('DateTime') so that both source schemas declare the same type.",
                    "code": "FIELD_ARGUMENT_TYPES_NOT_MERGEABLE",
                    "severity": "Error",
                    "coordinate": "User.field(argument:)",
                    "member": "argument",
                    "schema": "A",
                    "extensions": {}
                }
                """
            ]);
    }

    // Arguments are not mergeable if the element types are different in kind or name.
    [Fact]
    public void Validate_FieldArgumentTypesNotMergeableDifferentListTypes_Fails()
    {
        AssertInvalid(
            [
                """
                type User {
                    field(argument: [String]): String
                }
                """,
                """
                type User {
                    field(argument: [DateTime]): String
                }
                """
            ],
            [
                """
                {
                    "message": "The argument 'User.field(argument:)' has a different type shape in schema 'A' than it does in schema 'B'.",
                    "resolution": "Change the type of the argument 'User.field(argument:)' in schema 'A' ('[String]') or in schema 'B' ('[DateTime]') so that both source schemas declare the same type.",
                    "code": "FIELD_ARGUMENT_TYPES_NOT_MERGEABLE",
                    "severity": "Error",
                    "coordinate": "User.field(argument:)",
                    "member": "argument",
                    "schema": "A",
                    "extensions": {}
                }
                """
            ]);
    }

    // More than two schemas.
    [Fact]
    public void Validate_FieldArgumentTypesNotMergeableTwice_Fails()
    {
        AssertInvalid(
            [
                """
                type User {
                    field(argument: [String]): String
                }
                """,
                """
                type User {
                    field(argument: [DateTime]): String
                }
                """,
                """
                type User {
                    field(argument: [Int]): String
                }
                """
            ],
            [
                """
                {
                    "message": "The argument 'User.field(argument:)' has a different type shape in schema 'A' than it does in schema 'B'.",
                    "resolution": "Change the type of the argument 'User.field(argument:)' in schema 'A' ('[String]') or in schema 'B' ('[DateTime]') so that both source schemas declare the same type.",
                    "code": "FIELD_ARGUMENT_TYPES_NOT_MERGEABLE",
                    "severity": "Error",
                    "coordinate": "User.field(argument:)",
                    "member": "argument",
                    "schema": "A",
                    "extensions": {}
                }
                """,
                """
                {
                    "message": "The argument 'User.field(argument:)' has a different type shape in schema 'B' than it does in schema 'C'.",
                    "resolution": "Change the type of the argument 'User.field(argument:)' in schema 'B' ('[DateTime]') or in schema 'C' ('[Int]') so that both source schemas declare the same type.",
                    "code": "FIELD_ARGUMENT_TYPES_NOT_MERGEABLE",
                    "severity": "Error",
                    "coordinate": "User.field(argument:)",
                    "member": "argument",
                    "schema": "B",
                    "extensions": {}
                }
                """
            ]);
    }

    [Fact]
    public void Validate_Should_NameBothTypes_When_ArgumentTypesAreNotMergeable()
    {
        // arrange
        var schemas = CreateSchemaDefinitions(
        [
            """
            type User {
                field(argument: [String!]): String
            }
            """,
            """
            type User {
                field(argument: Int): String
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
            "Change the type of the argument 'User.field(argument:)' in schema 'A' ('[String!]') "
            + "or in schema 'B' ('Int') so that both source schemas declare the same type.",
            entry.Resolution);
    }

    [Fact]
    public void Validate_Should_NameBothKinds_When_ArgumentTypeKindsDiffer()
    {
        AssertInvalid(
            [
                """
                type User {
                    field(argument: Tag): String
                }

                enum Tag {
                    VALUE
                }
                """,
                """
                type User {
                    field(argument: Tag): String
                }

                scalar Tag
                """
            ],
            [
                """
                {
                    "message": "The argument 'User.field(argument:)' has a different type shape in schema 'A' than it does in schema 'B'.",
                    "resolution": "'User.field(argument:)' has the type 'Tag' in both source schemas, but 'Tag' has a different kind in schema 'A' ('Enum') than it does in schema 'B' ('Scalar'). Define 'Tag' with the same kind in both source schemas, or rename the type in one of them.",
                    "code": "FIELD_ARGUMENT_TYPES_NOT_MERGEABLE",
                    "severity": "Error",
                    "coordinate": "User.field(argument:)",
                    "member": "argument",
                    "schema": "A",
                    "extensions": {}
                }
                """
            ]);
    }
}
