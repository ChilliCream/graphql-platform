using HotChocolate.Language;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Validation;

public sealed class MaxDepthRuleTests : DocumentValidatorVisitorTestBase
{
    public MaxDepthRuleTests()
        : base(b => b.AddMaxExecutionDepthRule(3, skipIntrospectionFields: false))
    {
    }

    [Fact]
    public void MaxDepth3_QueryWith4Levels_MaxDepthReached()
    {
        ExpectErrors(
            """
            query {
              level1_1 {
                level2_1 {
                  level3_1 {
                    level4
                  }
                }
              }
              level1_2
              level1_2
              {
                level2_2
                level2_3
                {
                  level3_2
                }
              }
            }
            """
        );
    }

    [Fact]
    public void MaxDepth3_QueryWith4LevelsViaFragments_MaxDepthReached()
    {
        ExpectErrors(
            """
            query {
              level1_1 {
                ... level2
              }
            }

            fragment level2 on Level2
            {
              level2_1 {
                ... level3
              }
            }

            fragment level3 on Level3
            {
              level3_1 {
                ... level4
              }
            }

            fragment level4 on Level4
            {
              level4
            }
            """
        );
    }

    [Fact]
    public void MaxDepth3_QueryWith4LevelsWithInlineFragment_MaxDepthReached()
    {
        ExpectErrors(
            """
            query {
              level1_1 {
                ... on Level2 {
                  level2_1 {
                    ... on Level3 {
                      level3_1
                      {
                        level4
                      }
                    }
                  }
                }
              }
            }
            """
        );
    }

    [Fact]
    public void MaxDepth3_IntrospectionQuery_Exceeds_Allowed_Depth_Error()
    {
        ExpectErrors(
            """
            query {
              __schema {
                types {
                  fields {
                    type {
                      kind
                      name
                      ofType {
                        kind
                        name
                        ofType {
                          kind
                          name
                          ofType {
                            kind
                            name
                          }
                        }
                      }
                    }
                  }
                }
              }
            }
            """
        );
    }

    [Fact]
    public void MaxDepth3_QueryWith3Levels_Valid()
    {
        ExpectValid(
            """
            query {
              level1_1 {
                level2_1 {
                  level3_1
                }
              }
              level1_2
              level1_2
              {
                level2_2
                level2_3
                {
                  level3_2
                }
              }
            }
            """
        );
    }

    [Fact]
    public void MaxDepth3_QueryWith3LevelsViaFragments_Valid()
    {
        ExpectValid(
            """
            query {
              level1_1 {
                ... level2
              }
            }

            fragment level2 on Level2
            {
              level2_1 {
                ... level3
              }
            }

            fragment level3 on Level3
            {
              level3_1
            }
            """
        );
    }

    [Fact]
    public void MaxDepth3_QueryWith3LevelsWithInlineFragment_Valid()
    {
        // arrange
        ExpectValid(
            """
            query {
              level1_1 {
                ... on Level2 {
                  level2_1 {
                    ... on Level3 {
                      level3_1
                    }
                  }
                }
              }
            }
            """
        );
    }

    [Fact]
    public void Validate_Should_ReportMaxDepthOverflow_When_LaterSpreadOfFragmentExceedsLimit()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {                        # {
              human {                #   human {
                ...b                 #     relatives {
                ...a                 #       name
              }                      #     }
            }                        #     relatives {
                                     #       relatives {
            fragment a on Human {    #         name
              relatives {            #       }
                ...b                 #     }
              }                      #   }
            }                        # }

            fragment b on Human {
              relatives {
                name
              }
            }
            """);

        var context = ValidationUtils.CreateContext(document);

        // act
        Rule.Validate(context, document);

        // assert
        var error = Assert.Single(context.Errors);
        Assert.Equal(
            "The GraphQL document has an execution depth of 4 "
            + "which exceeds the max allowed execution depth of 3.",
            error.Message);
    }

    [Fact]
    public void Validate_Should_Succeed_When_FragmentIsSpreadTwiceWithinLimit()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {                        # {
              human {                #   human {
                ...b                 #     name
                ...a                 #     relatives {
              }                      #       name
            }                        #     }
                                     #   }
            fragment a on Human {    # }
              relatives {
                ...b
              }
            }

            fragment b on Human {
              name
            }
            """);

        var context = ValidationUtils.CreateContext(document);

        // act
        Rule.Validate(context, document);

        // assert
        Assert.Empty(context.Errors);
    }

    [Fact]
    public void Validate_Should_ReportMaxDepthOverflow_When_FragmentFollowsDeeperSelection()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {                        # {
              human {                #   human {
                relatives {          #     relatives {
                  relatives {        #       relatives {
                    relatives {      #         relatives {
                      name           #           name
                    }                #         }
                  }                  #       }
                }                    #     }
                ...a                 #     name
                relatives {          #     relatives {
                  ...a               #       name
                }                    #     }
              }                      #   }
            }                        # }

            fragment a on Human {
              name
            }
            """);

        var context = ValidationUtils.CreateContext(document);

        // act
        Rule.Validate(context, document);

        // assert
        var error = Assert.Single(context.Errors);
        Assert.Equal(
            "The GraphQL document has an execution depth of 5 "
            + "which exceeds the max allowed execution depth of 3.",
            error.Message);
    }

    [Fact]
    public void Validate_Should_ReportFragmentVisitsOverflow_When_BudgetIsSpentBeforeMeasuring()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {                        # {
              human {                #   human {
                ...c                 #     name
                ...b                 #     name
                ...a                 #     relatives {
              }                      #       relatives {
            }                        #         relatives {
                                     #           relatives {
            fragment a on Human {    #             name
              relatives {            #           }
                relatives {          #         }
                  relatives {        #       }
                    relatives {      #     }
                      name           #   }
                    }                # }
                  }
                }
              }
            }

            fragment b on Human {
              name
            }

            fragment c on Human {
              name
            }
            """);

        var context = ValidationUtils.CreateContext(document, maxAllowedFragmentVisits: 2);

        // act
        Rule.Validate(context, document);

        // assert
        var error = Assert.Single(context.Errors);
        Assert.Equal("Maximum allowed fragment visits were exceeded.", error.Message);
        Assert.Equal("HC0137", error.Code);
    }

    [Fact]
    public void Validate_Should_Succeed_When_FragmentsFormCycle()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {
              human {
                ...a
              }
            }

            fragment a on Human {
              relatives {
                ...b
              }
            }

            fragment b on Human {
              relatives {
                ...a
              }
            }
            """);

        var context = ValidationUtils.CreateContext(document);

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
              human {
                ...missing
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
