using HotChocolate.Language;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Validation;

public sealed class IntrospectionDepthRuleTests()
    : DocumentValidatorVisitorTestBase(b => b.AddIntrospectionDepthRule())
{
    [Fact]
    public void Introspection_With_Cycles_Will_Fail()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(FileResource.Open("introspection_with_cycle.graphql"));
        var context = ValidationUtils.CreateContext(document);

        // act
        Rule.Validate(context, document);

        // assert
        Assert.Equal(
            "Maximum allowed introspection depth exceeded.",
            Assert.Single(context.Errors).Message);
    }

    [Fact]
    public void Introspection_Without_Cycles()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(FileResource.Open("introspection_without_cycle.graphql"));
        var context = ValidationUtils.CreateContext(document);

        // act
        Rule.Validate(context, document);

        // assert
        Assert.Empty(context.Errors);
    }

    [Fact]
    public void Validate_Should_ReportIntrospectionDepthOverflow_When_LaterSpreadExceedsLimit()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {                              # {
                __type(name: "Human") {    #     __type(name: "Human") {
                    ...b                   #         fields {
                    ...a                   #             name
                }                          #         }
            }                              #         fields {
                                           #             type {
            fragment a on __Type {         #                 fields {
                fields {                   #                     name
                    type {                 #                 }
                        ...b               #             }
                    }                      #         }
                }                          #     }
            }                              # }

            fragment b on __Type {
                fields {
                    name
                }
            }
            """);

        var context = ValidationUtils.CreateContext(document);

        // act
        Rule.Validate(context, document);

        // assert
        Assert.Equal(
            "Maximum allowed introspection depth exceeded.",
            Assert.Single(context.Errors).Message);
    }

    [Fact]
    public void Validate_Should_Succeed_When_FragmentIsSpreadTwiceWithinLimit()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {                              # {
                __type(name: "Human") {    #     __type(name: "Human") {
                    ...b                   #         fields {
                    ...a                   #             name
                }                          #         }
            }                              #         ofType {
                                           #             fields {
            fragment a on __Type {         #                 name
                ofType {                   #             }
                    ...b                   #         }
                }                          #     }
            }                              # }

            fragment b on __Type {
                fields {
                    name
                }
            }
            """);

        var context = ValidationUtils.CreateContext(document);

        // act
        Rule.Validate(context, document);

        // assert
        Assert.Empty(context.Errors);
    }
}
