using HotChocolate.Language;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Validation;

public sealed class MaxAllowedFieldCycleDepthRuleTests()
    : DocumentValidatorVisitorTestBase(b => b.AddMaxAllowedFieldCycleDepthRule())
{
    [Fact]
    public void Max_3_Cycles_Allowed_Success()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {
                human {
                    relatives {
                        relatives {
                            relatives {
                                name
                            }
                        }
                    }
                }
            }
            """);

        var context = ValidationUtils.CreateContext(document);

        // act
        Rule.Validate(context, document);

        // assert
        Assert.Empty(context.Errors);
        Assert.False(context.FatalErrorDetected);
        Assert.False(context.UnexpectedErrorsDetected);
    }

    [Fact]
    public void Max_3_Cycles_Allowed_Fail()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {
                human {
                    relatives {
                        relatives {
                            relatives {
                                relatives {
                                    name
                                }
                            }
                        }
                    }
                }
            }
            """);

        var context = ValidationUtils.CreateContext(document);

        // act
        Rule.Validate(context, document);

        // assert
        Assert.Equal(
            "Maximum allowed coordinate cycle depth was exceeded.",
            Assert.Single(context.Errors).Message);
        Assert.True(context.FatalErrorDetected);
        Assert.False(context.UnexpectedErrorsDetected);
    }

    [Fact]
    public void Max_2_Relative_Field_Allowed_Success()
    {
        // arrange
        var validator =
            DocumentValidatorBuilder.New()
                .AddMaxAllowedFieldCycleDepthRule(
                    null,
                    [(new SchemaCoordinate("Human", "relatives"), 2)])
                .ModifyOptions(o => o.MaxAllowedErrors = int.MaxValue)
                .Build();

        var rule = validator.Rules[0];

        var document = Utf8GraphQLParser.Parse(
            """
            {
                human {
                    relatives {
                        relatives {
                            name
                        }
                    }
                }
            }
            """);

        var context = ValidationUtils.CreateContext(document);

        // act
        rule.Validate(context, document);

        // assert
        Assert.Empty(context.Errors);
        Assert.False(context.FatalErrorDetected);
        Assert.False(context.UnexpectedErrorsDetected);
    }

    [Fact]
    public void Max_1_Relative_Field_Allowed_Fail()
    {
        // arrange
        var validator =
            DocumentValidatorBuilder.New()
                .AddMaxAllowedFieldCycleDepthRule(
                    null,
                    [(new SchemaCoordinate("Human", "relatives"), 1)])
                .ModifyOptions(o => o.MaxAllowedErrors = int.MaxValue)
                .Build();

        var rule = validator.Rules[0];

        var document = Utf8GraphQLParser.Parse(
            """
            {
                human {
                    relatives {
                        relatives {
                            name
                        }
                    }
                }
            }
            """);

        var context = ValidationUtils.CreateContext(document);

        // act
        rule.Validate(context, document);

        // assert
        Assert.Equal(
            "Maximum allowed coordinate cycle depth was exceeded.",
            Assert.Single(context.Errors).Message);
        Assert.True(context.FatalErrorDetected);
        Assert.False(context.UnexpectedErrorsDetected);
    }

    [Fact]
    public void Validate_Should_ReportCycleDepthOverflow_When_LaterSpreadOfFragmentExceedsLimit()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {                          # {
                human {                #     human {
                    ...b               #         relatives {
                    ...a               #             name
                }                      #         }
            }                          #         relatives {
                                       #             relatives {
            fragment a on Human {      #                 relatives {
                relatives {            #                     relatives {
                    relatives {        #                         name
                        relatives {    #                     }
                            ...b       #                 }
                        }              #             }
                    }                  #         }
                }                      #     }
            }                          # }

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
        Assert.Equal("Maximum allowed coordinate cycle depth was exceeded.", error.Message);
        Assert.Equal(new Location(line: 12, column: 17), Assert.Single(error.Locations!));
        Assert.True(context.FatalErrorDetected);
    }

    [Fact]
    public void Validate_Should_Succeed_When_FragmentIsSpreadTwiceWithinLimit()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {                        # {
                human {              #     human {
                    ...b             #         relatives {
                    ...a             #             name
                }                    #         }
            }                        #         relatives {
                                     #             relatives {
            fragment a on Human {    #                 relatives {
                relatives {          #                     name
                    relatives {      #                 }
                        ...b         #             }
                    }                #         }
                }                    #     }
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
        Assert.Empty(context.Errors);
    }

    [Fact]
    public void Validate_Should_ReportCycleDepthOverflow_When_NestedFragmentsSpreadInReverse()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {                        # {
                human {              #     human {
                    ...c             #         relatives {
                    ...b             #             relatives {
                    ...a             #                 name
                }                    #             }
            }                        #         }
                                     #         name
            fragment a on Human {    #         relatives {
                relatives {          #             relatives {
                    ...b             #                 relatives {
                }                    #                     name
            }                        #                 }
                                     #             }
            fragment b on Human {    #         }
                name                 #         relatives {
                relatives {          #             name
                    ...c             #             relatives {
                }                    #                 relatives {
            }                        #                     relatives {
                                     #                         name
            fragment c on Human {    #                     }
                relatives {          #                 }
                    relatives {      #             }
                        name         #         }
                    }                #     }
                }                    # }
            }
            """);

        var context = ValidationUtils.CreateContext(document);

        // act
        Rule.Validate(context, document);

        // assert
        Assert.Equal(
            "Maximum allowed coordinate cycle depth was exceeded.",
            Assert.Single(context.Errors).Message);
    }

    [Fact]
    public void Validate_Should_ReportCycleDepthOverflow_When_OtherOperationSpreadsFragmentDeeper()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            query first {                  # query first {
                human {                    #     human {
                    ...b                   #         relatives {
                }                          #             name
            }                              #         }
                                           #     }
            query second {                 # }
                human {
                    relatives {            # query second {
                        relatives {        #     human {
                            relatives {    #         relatives {
                                ...b       #             relatives {
                            }              #                 relatives {
                        }                  #                     relatives {
                    }                      #                         name
                }                          #                     }
            }                              #                 }
                                           #             }
            fragment b on Human {          #         }
                relatives {                #     }
                    name                   # }
                }
            }
            """);

        var context = ValidationUtils.CreateContext(document);

        // act
        Rule.Validate(context, document);

        // assert
        var error = Assert.Single(context.Errors);
        Assert.Equal("Maximum allowed coordinate cycle depth was exceeded.", error.Message);
        Assert.Equal(new Location(line: 12, column: 21), Assert.Single(error.Locations!));
    }

    [Fact]
    public void Validate_Should_ReportCycleDepthOverflow_When_LaterSpreadIsInsideInlineFragment()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {                              # {
                human {                    #     human {
                    ...b                   #         relatives {
                    ...a                   #             name
                }                          #         }
            }                              #         relatives {
                                           #             relatives {
            fragment a on Human {          #                 ... on Human {
                relatives {                #                     relatives {
                    relatives {            #                         relatives {
                        ... on Human {     #                             name
                            relatives {    #                         }
                                ...b       #                     }
                            }              #                 }
                        }                  #             }
                    }                      #         }
                }                          #     }
            }                              # }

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
        Assert.Equal(
            "Maximum allowed coordinate cycle depth was exceeded.",
            Assert.Single(context.Errors).Message);
    }

    [Fact]
    public void Validate_Should_ReportCycleDepthOverflow_When_FragmentIsFirstMeasuredInFragment()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {                          # {
                human {                #     human {
                    ...a               #         relatives {
                    relatives {        #             relatives {
                        relatives {    #                 name
                            ...a       #             }
                        }              #         }
                    }                  #         relatives {
                }                      #             relatives {
            }                          #                 relatives {
                                       #                     relatives {
            fragment a on Human {      #                         name
                relatives {            #                     }
                    ...b               #                 }
                }                      #             }
            }                          #         }
                                       #     }
            fragment b on Human {      # }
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
        Assert.Equal("Maximum allowed coordinate cycle depth was exceeded.", error.Message);
        Assert.Equal(new Location(line: 6, column: 17), Assert.Single(error.Locations!));
    }

    [Fact]
    public void Validate_Should_ReportFragmentVisitsOverflow_When_BudgetIsSpentBeforeMeasuring()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {                              # {
                human {                    #     human {
                    ...c                   #         name
                    ...b                   #         name
                    ...a                   #         relatives {
                }                          #             relatives {
            }                              #                 relatives {
                                           #                     relatives {
            fragment a on Human {          #                         name
                relatives {                #                     }
                    relatives {            #                 }
                        relatives {        #             }
                            relatives {    #         }
                                name       #     }
                            }              # }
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
