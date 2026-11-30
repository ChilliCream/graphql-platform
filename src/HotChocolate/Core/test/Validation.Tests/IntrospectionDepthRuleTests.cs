using HotChocolate.Language;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Validation;

public class IntrospectionDepthRuleTests : DocumentValidatorVisitorTestBase
{
    public IntrospectionDepthRuleTests()
        : base(b => b.AddIntrospectionDepthRule())
    {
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

        var context = ValidationUtils.CreateContext();
        context.Prepare(document);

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

        var context = ValidationUtils.CreateContext();
        context.Prepare(document);

        // act
        Rule.Validate(context, document);

        // assert
        Assert.Empty(context.Errors);
    }

    [Fact]
    public void
        Validate_Should_ReportIntrospectionDepthOverflow_When_NestedFragmentsSpreadInReverse()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {                              # {
                __type(name: "Human") {    #     __type(name: "Human") {
                    ...c                   #         fields {
                    ...b                   #             name
                    ...a                   #         }
                }                          #         ofType {
            }                              #             fields {
                                           #                 name
            fragment a on __Type {         #             }
                fields {                   #         }
                    type {                 #         fields {
                        ...b               #             type {
                    }                      #                 ofType {
                }                          #                     fields {
            }                              #                         name
                                           #                     }
            fragment b on __Type {         #                 }
                ofType {                   #             }
                    ...c                   #         }
                }                          #     }
            }                              # }

            fragment c on __Type {
                fields {
                    name
                }
            }
            """);

        var context = ValidationUtils.CreateContext();
        context.Prepare(document);

        // act
        Rule.Validate(context, document);

        // assert
        Assert.Equal(
            "Maximum allowed introspection depth exceeded.",
            Assert.Single(context.Errors).Message);
    }

    [Fact]
    public void
        Validate_Should_ReportIntrospectionDepthOverflow_When_OtherOperationSpreadsFragmentDeeper()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            query first {                  # query first {
                __type(name: "Human") {    #     __type(name: "Human") {
                    ...b                   #         fields {
                }                          #             name
            }                              #         }
                                           #     }
            query second {                 # }
                __type(name: "Human") {
                    fields {               # query second {
                        type {             #     __type(name: "Human") {
                            ...b           #         fields {
                        }                  #             type {
                    }                      #                 fields {
                }                          #                     name
            }                              #                 }
                                           #             }
            fragment b on __Type {         #         }
                fields {                   #     }
                    name                   # }
                }
            }
            """);

        var context = ValidationUtils.CreateContext();
        context.Prepare(document);

        // act
        Rule.Validate(context, document);

        // assert
        Assert.Equal(
            "Maximum allowed introspection depth exceeded.",
            Assert.Single(context.Errors).Message);
    }

    [Fact]
    public void
        Validate_Should_ReportIntrospectionDepthOverflow_When_LaterSpreadIsInsideInlineFragment()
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
            fragment a on __Type {         #                 ... on __Type {
                fields {                   #                     fields {
                    type {                 #                         name
                        ... on __Type {    #                     }
                            ...b           #                 }
                        }                  #             }
                    }                      #         }
                }                          #     }
            }                              # }

            fragment b on __Type {
                fields {
                    name
                }
            }
            """);

        var context = ValidationUtils.CreateContext();
        context.Prepare(document);

        // act
        Rule.Validate(context, document);

        // assert
        Assert.Equal(
            "Maximum allowed introspection depth exceeded.",
            Assert.Single(context.Errors).Message);
    }

    [Fact]
    public void
        Validate_Should_ReportIntrospectionDepthOverflow_When_FragmentIsFirstMeasuredInFragment()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {                              # {
                __type(name: "Human") {    #     __type(name: "Human") {
                    ...a                   #         ofType {
                    fields {               #             fields {
                        type {             #                 name
                            ...a           #             }
                        }                  #         }
                    }                      #         fields {
                }                          #             type {
            }                              #                 ofType {
                                           #                     fields {
            fragment a on __Type {         #                         name
                ofType {                   #                     }
                    ...b                   #                 }
                }                          #             }
            }                              #         }
                                           #     }
            fragment b on __Type {         # }
                fields {
                    name
                }
            }
            """);

        var context = ValidationUtils.CreateContext();
        context.Prepare(document);

        // act
        Rule.Validate(context, document);

        // assert
        Assert.Equal(
            "Maximum allowed introspection depth exceeded.",
            Assert.Single(context.Errors).Message);
    }

    [Fact]
    public void Validate_Should_Succeed_When_FragmentsFormCycle()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {
                __type(name: "Human") {
                    ...a
                }
            }

            fragment a on __Type {
                ofType {
                    ...b
                }
            }

            fragment b on __Type {
                ofType {
                    ...a
                }
            }
            """);

        var context = ValidationUtils.CreateContext();
        context.Prepare(document);

        // act
        Rule.Validate(context, document);

        // assert
        Assert.Empty(context.Errors);
        Assert.False(context.FatalErrorDetected);
    }

    [Fact]
    public void Validate_Should_Succeed_When_SpreadFragmentIsUnknown()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {
                __type(name: "Human") {
                    ...missing
                }
            }
            """);

        var context = ValidationUtils.CreateContext();
        context.Prepare(document);

        // act
        Rule.Validate(context, document);

        // assert
        Assert.Empty(context.Errors);
    }
}
