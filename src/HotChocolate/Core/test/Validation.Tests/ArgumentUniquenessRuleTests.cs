using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Validation;

public sealed class ArgumentUniquenessRuleTests
    : DocumentValidatorVisitorTestBase
{
    public ArgumentUniquenessRuleTests()
        : base(builder => builder.AddArgumentRules())
    {
    }

    [Fact]
    public void NoDuplicateArgument()
    {
        ExpectValid(
            """
            query {
              arguments {
                ... goodNonNullArg
              }
            }

            fragment goodNonNullArg on Arguments {
              nonNullBooleanArgField(nonNullBooleanArg: true)
            }
            """);
    }

    [Fact]
    public void DuplicateArgument()
    {
        ExpectErrors(
            """
            query {
              arguments {
                ... goodNonNullArg
              }
            }

            fragment goodNonNullArg on Arguments {
              nonNullBooleanArgField(nonNullBooleanArg: true, nonNullBooleanArg: true)
            }
            """,
            t => Assert.Equal(
                "More than one argument with the same name in an argument "
                + "set is ambiguous and invalid.",
                t.Message));
    }

    [Fact]
    public void Validate_Should_Report_When_ASpreadPassesTheSameArgumentTwice()
    {
        ExpectErrors(
            """
            {
                dog {
                    ...withVariable(atOtherHomes: true, atOtherHomes: false)
                }
            }

            fragment withVariable($atOtherHomes: Boolean) on Dog {
                isHouseTrained(atOtherHomes: $atOtherHomes)
            }
            """,
            FragmentArgumentParserOptions);
    }
}
