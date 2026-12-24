using HotChocolate.Language;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Validation;

public sealed class VariablesAreInputTypesRuleTests
    : DocumentValidatorVisitorTestBase
{
    public VariablesAreInputTypesRuleTests()
        : base(builder => builder.AddVariableRules())
    {
    }

    [Fact]
    public void QueriesWithValidVariableTypes()
    {
        // arrange
        var query = Utf8GraphQLParser.Parse(
            """
            query takesBoolean($atOtherHomes: Boolean) {
                dog {
                    isHouseTrained(atOtherHomes: $atOtherHomes)
                }
            }

            query takesComplexInput($complexInput: ComplexInput) {
                findDog(complex: $complexInput) {
                    name
                }
            }

            query TakesListOfBooleanBang($booleans: [Boolean!]) {
                booleanList(booleanListArg: $booleans)
            }
            """);
        var context = ValidationUtils.CreateContext(query);

        // act
        Rule.Validate(context, query);

        // assert
        Assert.Empty(context.Errors);
    }

    [Fact]
    public void QueriesWithInvalidVariableTypes()
    {
        ExpectErrors(
            """
            query takesCat($cat: Cat) {
                # ...
            }

            query takesDogBang($dog: Dog!) {
                # ...
            }

            query takesListOfPet($pets: [Pet]) {
                # ...
            }

            query takesCatOrDog($catOrDog: CatOrDog) {
                # ...
            }
            """);
    }

    [Fact]
    public void Validate_Should_Report_When_AFragmentDeclaresAnOutputTypeVariable()
    {
        ExpectErrors(
            """
            {
                dog {
                    ...withVariable(bad: null)
                }
            }

            fragment withVariable($bad: Dog) on Dog {
                name
            }
            """,
            FragmentArgumentParserOptions);
    }
}
