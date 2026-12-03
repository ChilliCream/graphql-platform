using HotChocolate.Fusion.Options;

namespace HotChocolate.Fusion.PreMergeValidationRules;

public sealed class EnumValuesMismatchRuleTests : RuleTestBase
{
    protected override object Rule { get; } =
        new EnumValuesMismatchRule(EnumValuesMergeBehavior.Auto);

    // In this example, both source schemas define "Genre" with the same value "FANTASY", satisfying
    // the rule.
    [Fact]
    public void Validate_NoEnumValuesMismatchSameValue_Succeeds()
    {
        AssertValid(
        [
            """
            enum Genre {
                FANTASY
            }
            """,
            """
            enum Genre {
                FANTASY
            }
            """
        ]);
    }

    // Here, the two definitions of "Genre" have shared values and additional values declared as
    // @inaccessible, satisfying the rule.
    [Fact]
    public void Validate_NoEnumValuesMismatchInaccessibleEnumValue_Succeeds()
    {
        AssertValid(
        [
            """
            enum Genre {
                FANTASY
                SCIENCE_FICTION @inaccessible
            }
            """,
            """
            enum Genre {
                FANTASY
            }
            """
        ]);
    }

    // Here, the two definitions of "Genre" have shared values in a differing order.
    [Fact]
    public void Validate_NoEnumValuesMismatchDifferingOrder_Succeeds()
    {
        AssertValid(
        [
            """
            enum Genre {
                FANTASY
                SCIENCE_FICTION @inaccessible
                ANIMATED
            }
            """,
            """
            enum Genre {
                ANIMATED
                FANTASY
                CRIME @inaccessible
            }
            """
        ]);
    }

    // Here, the two definitions of "Genre" have different values ("FANTASY" and "SCIENCE_FICTION"),
    // violating the rule.
    [Fact]
    public void Validate_EnumValuesMismatch_Fails()
    {
        AssertInvalid(
            [
                """
                enum Genre {
                    FANTASY
                }
                """,
                """
                enum Genre {
                    SCIENCE_FICTION
                }
                """
            ],
            [
                """
                {
                    "message": "The enum type 'Genre' in schema 'A' must define the value 'SCIENCE_FICTION'.",
                    "resolution": "Add the value 'SCIENCE_FICTION' to the enum type 'Genre' in schema 'A', or remove it from the other source schemas, so that all of them define the same values.",
                    "code": "ENUM_VALUES_MISMATCH",
                    "severity": "Error",
                    "coordinate": "Genre",
                    "member": "Genre",
                    "schema": "A",
                    "extensions": {}
                }
                """,
                """
                {
                    "message": "The enum type 'Genre' in schema 'B' must define the value 'FANTASY'.",
                    "resolution": "Add the value 'FANTASY' to the enum type 'Genre' in schema 'B', or remove it from the other source schemas, so that all of them define the same values.",
                    "code": "ENUM_VALUES_MISMATCH",
                    "severity": "Error",
                    "coordinate": "Genre",
                    "member": "Genre",
                    "schema": "B",
                    "extensions": {}
                }
                """
            ]);
    }
}
