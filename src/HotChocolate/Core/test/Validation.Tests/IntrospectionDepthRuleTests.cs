using CookieCrumble;
using HotChocolate.Language;
using HotChocolate.Validation.Options;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Validation;

public class IntrospectionDepthRuleTests()
    : DocumentValidatorVisitorTestBase(b => b.AddIntrospectionDepthRule())
{
    [Fact] public void Introspection_With_Cycles_Will_Fail()
    {
        // arrange
        IDocumentValidatorContext context = ValidationUtils.CreateContext();

        var query = Utf8GraphQLParser.Parse(FileResource.Open("introspection_with_cycle.graphql"));
        context.Prepare(query);

        // act
        Rule.Validate(context, query);

        // assert
        Assert.Equal(
            "Maximum allowed introspection depth exceeded.",
            Assert.Single(context.Errors).Message);
    }

    [Fact]
    public void Introspection_Without_Cycles()
    {
        // arrange
        IDocumentValidatorContext context = ValidationUtils.CreateContext();

        var query = Utf8GraphQLParser.Parse(FileResource.Open("introspection_without_cycle.graphql"));
        context.Prepare(query);

        // act
        Rule.Validate(context, query);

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
}

public class MaxAllowedFieldCycleDepthRuleTests()
    : DocumentValidatorVisitorTestBase(b => b.AddMaxAllowedFieldCycleDepthRule())
{
    [Fact]
    public void Max_3_Cycles_Allowed_Success()
    {
        // arrange
        IDocumentValidatorContext context = ValidationUtils.CreateContext();

        var query = Utf8GraphQLParser.Parse(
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
        context.Prepare(query);

        // act
        Rule.Validate(context, query);

        // assert
        Assert.Empty(context.Errors);
        Assert.False(context.FatalErrorDetected);
        Assert.False(context.UnexpectedErrorsDetected);
    }

    [Fact]
    public void Max_3_Cycles_Allowed_Fail()
    {
        // arrange
        IDocumentValidatorContext context = ValidationUtils.CreateContext();

        var query = Utf8GraphQLParser.Parse(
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
        context.Prepare(query);

        // act
        Rule.Validate(context, query);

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
        var serviceCollection = new ServiceCollection();

        var builder = serviceCollection
            .AddValidation()
            .ConfigureValidation(c => c.RulesModifiers.Add((_, r) => r.Rules.Clear()))
            .ModifyValidationOptions(o => o.MaxAllowedErrors = int.MaxValue);
        builder.AddMaxAllowedFieldCycleDepthRule(
            null,
            [(new SchemaCoordinate("Human", "relatives"), 2)]);

        IServiceProvider services = serviceCollection.BuildServiceProvider();

        var rule = services
            .GetRequiredService<IValidationConfiguration>()
            .GetRules(Schema.DefaultName).First();

        IDocumentValidatorContext context = ValidationUtils.CreateContext();

        var query = Utf8GraphQLParser.Parse(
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
        context.Prepare(query);

        // act
        rule.Validate(context, query);

        // assert
        Assert.Empty(context.Errors);
        Assert.False(context.FatalErrorDetected);
        Assert.False(context.UnexpectedErrorsDetected);
    }

    [Fact]
    public void Max_1_Relative_Field_Allowed_Fail()
    {
        // arrange
        var serviceCollection = new ServiceCollection();

        var builder = serviceCollection
            .AddValidation()
            .ConfigureValidation(c => c.RulesModifiers.Add((_, r) => r.Rules.Clear()))
            .ModifyValidationOptions(o => o.MaxAllowedErrors = int.MaxValue);
        builder.AddMaxAllowedFieldCycleDepthRule(
            null,
            [(new SchemaCoordinate("Human", "relatives"), 1)]);

        IServiceProvider services = serviceCollection.BuildServiceProvider();

        var rule = services
            .GetRequiredService<IValidationConfiguration>()
            .GetRules(Schema.DefaultName).First();

        IDocumentValidatorContext context = ValidationUtils.CreateContext();

        var query = Utf8GraphQLParser.Parse(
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
        context.Prepare(query);

        // act
        rule.Validate(context, query);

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

        var context = ValidationUtils.CreateContext();
        context.Prepare(document);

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

        var context = ValidationUtils.CreateContext();
        context.Prepare(document);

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

        var context = ValidationUtils.CreateContext();
        context.Prepare(document);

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

        var context = ValidationUtils.CreateContext();
        context.Prepare(document);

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

        var context = ValidationUtils.CreateContext();
        context.Prepare(document);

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

        var context = ValidationUtils.CreateContext();
        context.Prepare(document);

        // act
        Rule.Validate(context, document);

        // assert
        var error = Assert.Single(context.Errors);
        Assert.Equal("Maximum allowed coordinate cycle depth was exceeded.", error.Message);
        Assert.Equal(new Location(line: 6, column: 17), Assert.Single(error.Locations!));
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
                human {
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
