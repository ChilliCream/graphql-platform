using System.Diagnostics.CodeAnalysis;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using HotChocolate.Language;
using HotChocolate.StarWars;

namespace HotChocolate.Validation;

public class DocumentValidatorTests
{
    [Fact]
    public void DocumentIsNull()
    {
        // arrange
        var schema = ValidationUtils.CreateSchema();
        var queryValidator = CreateValidator();

        // act
        void Error() =>
            queryValidator.Validate(
                schema,
                null!);

        // assert
        Assert.Throws<ArgumentNullException>(Error);
    }

    [Fact]
    public void SchemaIsNull()
    {
        // arrange
        var queryValidator = CreateValidator();

        // act
        void Error() =>
            queryValidator.Validate(
                null!,
                new DocumentNode(null, new List<IDefinitionNode>()));

        // assert
        Assert.Throws<ArgumentNullException>(Error);
    }

    [Fact]
    public void QueryWithTypeSystemDefinitions()
    {
        ExpectErrors(
            """
            query getDogName {
                dog {
                    name
                    color
                }
            }

            extend type Dog {
                color: String
            }
            """,
            t => Assert.Equal(
                "A document containing TypeSystemDefinition "
                + "is invalid for execution.",
                t.Message),
            t => Assert.Equal(
                "The field `color` does not exist "
                + "on the type `Dog`.",
                t.Message));
    }

    [Fact]
    public void QueryWithOneAnonymousAndOneNamedOperation()
    {
        ExpectErrors(
            """
            {
                dog {
                    name
                }
            }

            query getName {
                dog {
                    owner {
                        name
                    }
                }
            }
            """,
            t =>
            {
                Assert.Equal(
                    "GraphQL allows a short‐hand form for defining query "
                    + "operations when only that one operation exists in "
                    + "the document.",
                    t.Message);
            });
    }

    [Fact]
    public void TwoQueryOperationsWithTheSameName()
    {
        ExpectErrors(
            """
            query getName {
                dog {
                    name
                }
            }

            query getName {
                dog {
                    owner {
                        name
                    }
                }
            }
            """,
            t => Assert.Equal(
                "The operation name `getName` is not unique.",
                t.Message));
    }

    [Fact]
    public void OperationWithTwoVariablesThatHaveTheSameName()
    {
        ExpectErrors(
            """
            query houseTrainedQuery(
                $atOtherHomes: Boolean, $atOtherHomes: Boolean) {
                dog {
                    isHouseTrained(atOtherHomes: $atOtherHomes)
                }
            }
            """,
            t => Assert.Equal(
                "A document containing operations that "
                + "define more than one variable with the same "
                + "name is invalid for execution.",
                t.Message));
    }

    [Fact]
    public void DuplicateArgument()
    {
        ExpectErrors(
            """
                {
                    arguments {
                        ... goodNonNullArg
                    }
                }
                fragment goodNonNullArg on Arguments {
                    nonNullBooleanArgField(
                        nonNullBooleanArg: true, nonNullBooleanArg: true)
                }
            """,
            t => Assert.Equal(
                "More than one argument with the same name in an argument set "
                + "is ambiguous and invalid.",
                t.Message));
    }

    [Fact]
    public void MissingRequiredArgNonNullBooleanArg()
    {
        ExpectErrors(
            """
                {
                    arguments {
                        ... missingRequiredArg
                    }
                }

                fragment missingRequiredArg on Arguments {
                    nonNullBooleanArgField(nonNullBooleanArg: null)
                }
            """,
            t => Assert.Equal(
                "The argument `nonNullBooleanArg` is required.",
                t.Message));
    }

    [Fact]
    public void DisallowedSecondRootField()
    {
        ExpectErrors(
            """
            subscription sub {
                newMessage {
                    body
                    sender
                }
                disallowedSecondRootFieldNonExisting
            }
            """,
            t => Assert.Equal(
                "The field `disallowedSecondRootFieldNonExisting` does not exist "
                + "on the type `Subscription`.",
                t.Message),
            t => Assert.Equal(
                "Subscription operations must have exactly one root field.",
                t.Message));
    }

    [Fact]
    public void EmptySubscription_Should_ReportRootSelectionAndSingleRootFieldErrors()
    {
        ExpectErrors(
            """
            subscription { }
            """,
            t => Assert.Equal(
                "Operation `Unnamed` has an empty selection set. Root types without "
                + "selections are disallowed.",
                t.Message),
            t => Assert.Equal(
                "Subscription operations must have exactly one root field.",
                t.Message));
    }

    [Fact]
    public void EmptyQuery_Should_BeValid_WhenEnabled()
    {
        // arrange
        var validator = CreateValidator(b => b.ModifyOptions(o => o.EnableEmptySelectionSets = true));

        // act
        var result = validator.Validate(ValidationUtils.CreateSchema(), Utf8GraphQLParser.Parse("{ }"));

        // assert
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void EmptyQuery_Should_BeInvalid_WhenDisabled()
    {
        // arrange
        var validator = CreateValidator();

        // act
        var result = validator.Validate(ValidationUtils.CreateSchema(), Utf8GraphQLParser.Parse("{ }"));

        // assert
        Assert.Equal(
            "Operation `Unnamed` has an empty selection set. Root types without selections are disallowed.",
            Assert.Single(result.Errors).Message);
    }

    [Fact]
    public void EmptySubscription_Should_ReportRootSelectionAndSingleRootFieldErrors_WhenEnabled()
    {
        // arrange
        var validator = CreateValidator(b => b.ModifyOptions(o => o.EnableEmptySelectionSets = true));

        // act
        var result =
            validator.Validate(ValidationUtils.CreateSchema(), Utf8GraphQLParser.Parse("subscription { }"));

        // assert
        Assert.Collection(
            result.Errors,
            t => Assert.Equal(
                "Operation `Unnamed` has an empty selection set. Root types without selections are disallowed.",
                t.Message),
            t => Assert.Equal("Subscription operations must have exactly one root field.", t.Message));
    }

    [Fact]
    public void CovariantFields_Should_Merge_WhenEnabled()
    {
        // arrange
        var schema =
            SchemaBuilder.New()
                .AddDocumentFromString(
                    """
                    interface Item {
                        label: String
                    }

                    type OptionalItem implements Item {
                        label: String
                    }

                    type RequiredItem implements Item {
                        label: String!
                    }

                    type Query {
                        item: Item
                    }
                    """)
                .Use(_ => _ => default)
                .Create();
        var validator =
            CreateValidator(b => b.ModifyOptions(o => o.EnableCovariantFieldMerging = true));
        var document = Utf8GraphQLParser.Parse(
            """
            {
                item {
                    ... on OptionalItem {
                        label
                    }
                    ... on RequiredItem {
                        label
                    }
                }
            }
            """);

        // act
        var result = validator.Validate(schema, document);

        // assert
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void FieldIsNotDefinedOnTypeInFragment()
    {
        ExpectErrors(
            """
            {
                dog {
                    ... fieldNotDefined
                    ... aliasedLyingFieldTargetNotDefined
                }
            }

            fragment fieldNotDefined on Dog {
                meowVolume
            }

            fragment aliasedLyingFieldTargetNotDefined on Dog {
                barkVolume: kawVolume
            }
            """,
            t => Assert.Equal(
                "The field `meowVolume` does not exist "
                + "on the type `Dog`.",
                t.Message),
            t => Assert.Equal(
                "The field `kawVolume` does not exist "
                + "on the type `Dog`.",
                t.Message));
    }

    [Fact]
    public void VariableNotUsedWithinFragment()
    {
        ExpectErrors(
            """
            query variableNotUsedWithinFragment($atOtherHomes: Boolean) {
                dog {
                    ...isHouseTrainedWithoutVariableFragment
                }
            }

            fragment isHouseTrainedWithoutVariableFragment on Dog {
                barkVolume
            }
            """,
            t => Assert.Equal(
                "The following variables were not used: "
                + "atOtherHomes.",
                t.Message));
    }

    [Fact]
    public void SkipDirectiveIsInTheWrongPlace()
    {
        ExpectErrors(
            """
            query @skip(if: $foo) {
                field
            }
            """);
    }

    [Fact]
    public void QueriesWithInvalidVariableTypes()
    {
        // arrange
        ExpectErrors(
            null,
            DocumentValidatorBuilder.New()
                .AddDefaultRules()
                .ModifyOptions(o => o.MaxAllowedErrors = int.MaxValue)
                .Build(),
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
                """,
            t => Assert.Equal(
                "Operation `takesCat` has an empty selection set. Root types without "
                + "selections are disallowed.",
                t.Message),
            t => Assert.Equal(
                "Operation `takesDogBang` has an empty selection set. Root types without "
                + "selections are disallowed.",
                t.Message),
            t => Assert.Equal(
                "Operation `takesListOfPet` has an empty selection set. Root types without "
                + "selections are disallowed.",
                t.Message),
            t => Assert.Equal(
                "Operation `takesCatOrDog` has an empty selection set. Root types without "
                + "selections are disallowed.",
                t.Message),
            t => Assert.Equal(
                "The type of variable `cat` is not an input type.",
                t.Message),
            t => Assert.Equal(
                "The following variables were not used: cat.",
                t.Message),
            t => Assert.Equal(
                "The type of variable `dog` is not an input type.",
                t.Message),
            t => Assert.Equal(
                "The following variables were not used: dog.",
                t.Message),
            t => Assert.Equal(
                "The type of variable `pets` is not an input type.",
                t.Message),
            t => Assert.Equal(
                "The following variables were not used: pets.",
                t.Message),
            t => Assert.Equal(
                "The type of variable `catOrDog` is not an input type.",
                t.Message),
            t => Assert.Equal(
                "The following variables were not used: catOrDog.",
                t.Message));
    }

    [Fact]
    public void ConflictingBecauseAlias()
    {
        ExpectErrors(
            """
            fragment conflictingBecauseAlias on Dog {
                name: nickname
                name
            }
            """,
            t => Assert.Equal(
                "The specified fragment `conflictingBecauseAlias` "
                + "is not used within the current document.",
                t.Message));
    }

    [Fact]
    public void InvalidFieldArgName()
    {
        ExpectErrors(
            """
                {
                    dog {
                        ... invalidArgName
                    }
                }

                fragment invalidArgName on Dog {
                    doesKnowCommand(command: CLEAN_UP_HOUSE)
                }
            """,
            t => Assert.Equal(
                "The argument `command` does not exist.",
                t.Message),
            t => Assert.Equal(
                "The argument `dogCommand` is required.",
                t.Message));
    }

    [Fact]
    public void UnusedFragment()
    {
        ExpectErrors(
            """
            fragment nameFragment on Dog { # unused
                name
            }

            {
                dog {
                    name
                }
            }
            """,
            t => Assert.Equal(
                "The specified fragment `nameFragment` "
                + "is not used within the current document.",
                t.Message));
    }

    [Fact]
    public void DuplicateFragments()
    {
        ExpectErrors(
            """
                {
                    dog {
                        ...fragmentOne
                    }
                }

                fragment fragmentOne on Dog {
                    name
                }

                fragment fragmentOne on Dog {
                    owner {
                        name
                    }
                }
            """,
            t => Assert.Equal(
                "There are multiple fragments with the name `fragmentOne`.",
                t.Message));
    }

    [Fact]
    public void ScalarSelectionsNotAllowedOnInt()
    {
        ExpectErrors(
            """
            {
                dog {
                    barkVolume {
                        sinceWhen
                    }
                }
            }
            """,
            t => Assert.Equal(
                "Field \"barkVolume\" must not have a selection since type \"Int\" has no "
                + "subfields.",
                t.Message));
    }

    [Fact]
    public void InlineFragOnScalar()
    {
        ExpectErrors(
            """
                {
                    dog {
                        ... inlineFragOnScalar
                    }
                }

                fragment inlineFragOnScalar on Dog {
                    ... on Boolean {
                        somethingElse
                    }
                }
            """,
            t => Assert.Equal(
                "Fragments can only be declared on unions, interfaces, and objects.",
                t.Message));
    }

    [Fact]
    public void FragmentCycle1()
    {
        ExpectErrors(
            """
                {
                    dog {
                        ...nameFragment
                    }
                }

                fragment nameFragment on Dog {
                    name
                    ...barkVolumeFragment
                }

                fragment barkVolumeFragment on Dog {
                    barkVolume
                    ...nameFragment
                }
            """,
            t => Assert.Equal(
                "The graph of fragment spreads must not form any "
                + "cycles including spreading itself. Otherwise an "
                + "operation could infinitely spread or infinitely "
                + "execute on cycles in the underlying data.",
                t.Message));
    }

    [Fact]
    public void UndefinedFragment()
    {
        ExpectErrors(
            """
            {
                dog {
                    ...undefinedFragment
                }
            }
            """,
            t => Assert.Equal(
                "The specified fragment `undefinedFragment` "
                + "does not exist.",
                t.Message));
    }

    [Fact]
    public void FragmentDoesNotMatchType()
    {
        ExpectErrors(
            """
                {
                    dog {
                        ...fragmentDoesNotMatchType
                    }
                }

                fragment fragmentDoesNotMatchType on Human {
                    name
                }
            """,
            t => Assert.Equal(
                "The parent type does not match the type condition on "
                + "the fragment.",
                t.Message));
    }

    [Fact]
    public void NotExistingTypeOnInlineFragment()
    {
        ExpectErrors(
            """
            {
                dog {
                    ...inlineNotExistingType
                }
            }

            fragment inlineNotExistingType on Dog {
                ... on NotInSchema {
                    name
                }
            }
            """,
            t =>
            {
                Assert.Equal(
                    "Unknown type `NotInSchema`.",
                    t.Message);
            });
    }

    [Fact]
    public void InvalidInputObjectFieldsExist()
    {
        ExpectErrors(
            """
                {
                    findDog(complex: { favoriteCookieFlavor: "Bacon" })
                    {
                        name
                    }
                }
            """,
            t => Assert.Equal(
                "The specified input object field "
                + "`favoriteCookieFlavor` does not exist.",
                t.Message));
    }

    [Fact]
    public void RequiredFieldIsNull()
    {
        ExpectErrors(
            """
            {
                findDog2(complex: { name: null })
                {
                    name
                }
            }
            """,
            t => Assert.Equal(
                "`name` is a required field and cannot be null.",
                t.Message));
    }

    [Fact]
    public void NameFieldIsAmbiguous()
    {
        ExpectErrors(
            """
            {
                findDog(complex: { name: "A", name: "B" })
                {
                    name
                }
            }
            """,
            t =>
                Assert.Equal("There can be only one input field named `name`.", t.Message));
    }

    [Fact]
    public void UnsupportedDirective()
    {
        ExpectErrors(
            """
            {
                dog {
                    name @foo(bar: true)
                }
            }
            """,
            t => Assert.Equal(
                "The specified directive `foo` "
                + "is not supported by the current schema.",
                t.Message));
    }

    [Fact]
    public void StringIntoInt()
    {
        ExpectErrors(
            """
            {
                arguments {
                    ...stringIntoInt
                }
            }

            fragment stringIntoInt on Arguments {
                intArgField(intArg: "123")
            }
            """,
            t => Assert.Equal(
                "The specified argument value does not match the "
                + "argument type.",
                t.Message));
    }

    [Fact]
    public void MaxDepthRuleIsIncluded()
    {
        ExpectErrors(
            null,
            DocumentValidatorBuilder.New()
                .AddDefaultRules()
                .AddMaxExecutionDepthRule(1)
                .Build(),
            """
            query {
                catOrDog
                {
                    ... on Cat {
                        name
                    }
                }
            }
            """,
            t =>
            {
                Assert.Equal(
                    "The GraphQL document has an execution depth of 2 "
                    + "which exceeds the max allowed execution depth of 1.",
                    t.Message);
            });
    }

    [Fact]
    public void GoodBooleanArgDefault2()
    {
        ExpectValid(
            """
                query {
                    arguments {
                        ... goodBooleanArgDefault
                    }
                }

                fragment goodBooleanArgDefault on Arguments {
                    optionalNonNullBooleanArgField2
                }
            """);
    }

    [Fact]
    public void StarWars_Query_Is_Valid()
    {
        ExpectValid(
            SchemaBuilder.New()
                .AddStarWarsTypes()
                .Create(),
            null,
            FileResource.Open("StarWars_Request.graphql"));
    }

    [Fact]
    public void DuplicatesWillBeIgnoredOnFieldMerging()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddStarWarsTypes()
            .Create();

        var document = Utf8GraphQLParser.Parse(
            FileResource.Open("InvalidIntrospectionQuery.graphql"));

        var originalOperation = (OperationDefinitionNode)document.Definitions[0];
        var operationWithDuplicates = originalOperation.WithSelectionSet(
            originalOperation.SelectionSet.WithSelections(
                [
                    originalOperation.SelectionSet.Selections[0],
                    originalOperation.SelectionSet.Selections[0]
                ]));

        document = document.WithDefinitions(
            [
                .. document.Definitions.Skip(1),
                operationWithDuplicates
            ]);

        var validator = CreateValidator();

        // act
        var result = validator.Validate(schema, document);

        // assert
        Assert.False(result.HasErrors);
    }

    [Fact]
    public void Ensure_That_Merged_Fields_Are_Not_In_Violation_Of_Duplicate_Directives_Rule()
    {
        ExpectValid(
            """
            query ($a: Boolean!) {
                dog {
                    ... inlineFragOnScalar
                    owner @include(if: $a) {
                        address
                    }
                }
            }

            fragment inlineFragOnScalar on Dog {
                owner @include(if: $a) {
                    name
                }
            }
            """);
    }

    [Fact]
    public void Ensure_Recursive_Fragments_Fail()
    {
        ExpectErrors("fragment f on Query{...f} {...f}");
    }

    [Fact]
    public void Ensure_Recursive_Fragments_Fail_2()
    {
        ExpectErrors(
            """
            fragment f on Query {
                ...f
                f {
                    ...f
                    f {
                        ...f
                    }
                }
            }

            {...f}
            """);
    }

    [Fact]
    public void Short_Long_Names()
    {
        ExpectErrors(FileResource.Open("short_long_names_query.graphql"));
    }

    [Fact]
    public void Anonymous_empty_query_repeated_25000()
    {
        ExpectErrors(FileResource.Open("anonymous_empty_query_repeated_25000.graphql"));
    }

    [Fact]
    public void Type_query_repeated_6250()
    {
        ExpectErrors(FileResource.Open("__type_query_repeated_6250.graphql"));
    }

    [Fact]
    public void Typename_query_repeated_4167()
    {
        ExpectErrors(FileResource.Open("__typename_query_repeated_4167.graphql"));
    }

    [Fact]
    public void Typename_query()
    {
        ExpectValid(FileResource.Open("__typename_query.graphql"));
    }

    [Fact]
    public void Too_Many_Errors_Should_Be_Truncated()
    {
        ExpectErrors(
            """
            {
              field1: a
              field1: b
              field2: a
              field2: b
              field3: a
              field3: b
              field4: a
              field4: b
              field5: a
              field5: b
              field6: a
              field6: b
              field7: a
              field7: b
              field8: a
              field8: b
              field9: a
              field9: b
              field10: a
              field10: b
            }
            """);
    }

    [Fact]
    public void Too_Many_Error_Locations_Should_Be_Truncated()
    {
        ExpectErrors(
            """
            {
              # 10 locations, but only 5 are allowed per error
              field: a
              field: b
              field: c
              field: d
              field: e
              field: f
              field: g
              field: h
              field: i
              field: j
            }
            """);
    }

    [Fact]
    public void Deep_Fragment_Expansion()
    {
        ExpectValid(FileResource.Open("deep-fragment-expansion.graphql"));
    }

    [Fact]
    public void Introspection_Cycle_Detected()
        => ExpectErrors(FileResource.Open("introspection_with_cycle.graphql"));

    /// <summary>
    /// Fragment traversal bomb: each fragment spreads the next one N times.
    /// Without deduplication this creates N^(levels-1) traversals.
    /// Validation measures each fragment once, so this completes instantly and the
    /// operation is rejected because it exceeds the allowed number of selections.
    /// See: CVE-2025-32032
    /// </summary>
    [Fact]
    public void Fragment_Traversal_Bomb_Should_Complete_Quickly()
    {
        // 10 fragment levels, each spreading the next 50 times.
        // Without dedup: 50^9 ≈ 2×10^15 traversals (would hang forever).
        // With dedup: 10 fragment visits (completes instantly).
        var sb = new StringBuilder();
        sb.AppendLine("{...A}");

        const string names = "ABCDEFGHIJ";
        for (var i = 0; i < names.Length - 1; i++)
        {
            sb.Append($"fragment {names[i]} on Query {{");
            for (var j = 0; j < 50; j++)
            {
                if (j > 0)
                {
                    sb.Append(' ');
                }

                sb.Append($"...{names[i + 1]}");
            }

            sb.AppendLine("}");
        }

        sb.AppendLine($"fragment {names[^1]} on Query {{ __typename }}");

        ExpectMaxSelectionCountOverflow(sb.ToString());
    }

    /// <summary>
    /// Fragment expansion bomb: each fragment level doubles the number of
    /// field expansions via two aliased sub-selections that reference the
    /// same child fragment. At depth 20 this creates 2^20 ≈ 1M recursive
    /// expansions in naive implementations, and as many selections once the
    /// fragments are followed, so the operation is rejected.
    /// See: CVE-2025-32032
    /// </summary>
    [Fact]
    public void Fragment_Expansion_Bomb_Should_Complete_Quickly()
    {
        // 20 levels, 2 branches per level = 2^20 ≈ 1,048,576 expansions
        // in naive implementations. Fragment deduplication in the visitor
        // layer reduces this to O(depth) visits.
        const int depth = 20;
        var sb = new StringBuilder();
        sb.AppendLine("{ field { ...F0 } }");

        for (var i = 0; i < depth; i++)
        {
            sb.AppendLine(
                $"fragment F{i} on Query {{ fa: field {{ ...F{i + 1} }} fb: field {{ ...F{i + 1} }} }}");
        }

        sb.AppendLine($"fragment F{depth} on Query {{ __typename }}");

        ExpectMaxSelectionCountOverflow(sb.ToString());
    }

    /// <summary>
    /// Inline fragment amplification: multiple inline fragments on the same type,
    /// each with many aliased __typename fields, cause O(n²) comparisons in the
    /// overlapping-fields-can-be-merged rule.
    /// The parser's MaxAllowedFields limit (default 2048) catches this before
    /// validation even starts.
    /// See: CVE-2023-26144 (graphql-js)
    /// </summary>
    [Fact]
    public void Inline_Fragment_TypeName_Amplification_Should_Be_Rejected_By_Parser()
    {
        // 10 inline fragments × 500 aliased __typename fields = 5000 fields.
        // Exceeds the parser's MaxAllowedFields limit (2048).
        const int fragments = 10;
        const int fieldsPerFragment = 500;
        var sb = new StringBuilder();
        sb.AppendLine("{");

        for (var i = 0; i < fragments; i++)
        {
            sb.Append("  ... on Query {");
            for (var j = 0; j < fieldsPerFragment; j++)
            {
                if (j > 0)
                {
                    sb.Append(' ');
                }

                sb.Append($"f{j}: __typename");
            }

            sb.AppendLine("}");
        }

        sb.AppendLine("}");

        Assert.Throws<SyntaxException>(() => Utf8GraphQLParser.Parse(sb.ToString()));
    }

    [Fact]
    public void Validate_Should_RejectOperation_When_FragmentVisitsAreExhausted()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            query a {
              dog {
                ...budget
                ...nameFragment
              }
            }

            query b {
              dog {
                ...budget
                ...barkVolumeFragment
              }
            }

            fragment budget on Dog {
              name
            }

            fragment nameFragment on Dog {
              name
              ...barkVolumeFragment
            }

            fragment barkVolumeFragment on Dog {
              barkVolume
            }
            """);

        var validator = CreateValidator(b => b.ModifyOptions(o => o.MaxAllowedFragmentVisits = 2));

        // act
        var result = validator.Validate(ValidationUtils.CreateSchema(), document);

        // assert
        var error = Assert.Single(result.Errors);
        Assert.Equal("Maximum allowed fragment visits were exceeded.", error.Message);
        Assert.Equal(ErrorCodes.Validation.MaxFragmentVisitsOverflow, error.Code);
    }

    [Fact]
    public void Validate_Should_AcceptDocument_When_SpreadsAfterFragmentVisitLimitWereAlreadyVisited()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {
              dog {
                ...nameFragment
                ...barkVolumeFragment
                ...nameFragment
              }
            }

            fragment nameFragment on Dog {
              name
            }

            fragment barkVolumeFragment on Dog {
              barkVolume
              ...nameFragment
            }
            """);

        var validator = CreateValidator(b => b.ModifyOptions(o => o.MaxAllowedFragmentVisits = 2));

        // act
        var result = validator.Validate(ValidationUtils.CreateSchema(), document);

        // assert
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Validate_Should_RejectDocument_When_SharedFragmentExceedsRepeatedFragmentNodes()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            query q0 { ...F }
            query q1 { ...F }
            query q2 { ...F }
            query q3 { ...F }
            fragment F on Query { dog { name } }
            """);

        var validator = CreateValidator(
            b => b.ModifyOptions(o => o.MaxAllowedRepeatedFragmentNodes = 25));

        // act
        var result = validator.Validate(ValidationUtils.CreateSchema(), document);

        // assert
        var error = Assert.Single(result.Errors);
        Assert.Equal("Maximum allowed repeated fragment nodes were exceeded.", error.Message);
        Assert.Equal("HC0143", error.Code);
        Assert.Equal(4, Assert.Single(error.Locations!).Line);
    }

    [Fact]
    public void Validate_Should_AcceptDocument_When_SharedFragmentStaysBelowRepeatedFragmentNodes()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            query q0 { ...F }
            query q1 { ...F }
            query q2 { ...F }
            fragment F on Query { dog { name } }
            """);

        var validator = CreateValidator(
            b => b.ModifyOptions(o => o.MaxAllowedRepeatedFragmentNodes = 25));

        // act
        var result = validator.Validate(ValidationUtils.CreateSchema(), document);

        // assert
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Validate_Should_AcceptDocument_When_SharedFragmentReachesRepeatedFragmentNodes()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            query q0 { ...F }
            query q1 { ...F }
            query q2 { ...F }
            fragment F on Query { dog { name } }
            """);

        var validator = CreateValidator(
            b => b.ModifyOptions(o => o.MaxAllowedRepeatedFragmentNodes = 20));

        // act
        var result = validator.Validate(ValidationUtils.CreateSchema(), document);

        // assert
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Validate_Should_AcceptDocument_When_OneOperationSpreadsFragmentLargerThanLimit()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            query q0 { ...F }
            fragment F on Query { dog { name } }
            """);

        var validator = CreateValidator(
            b => b.ModifyOptions(o => o.MaxAllowedRepeatedFragmentNodes = 5));

        // act
        var result = validator.Validate(ValidationUtils.CreateSchema(), document);

        // assert
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Validate_Should_RejectDocument_When_OperationsShareFragmentBelowField()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            query q0 { dog { ...D } }
            query q1 { dog { ...D } }
            query q2 { dog { ...D } }
            fragment D on Dog { name }
            """);

        var validator = DocumentValidatorBuilder.New()
            .AddDirectiveRules()
            .ModifyOptions(o => o.MaxAllowedRepeatedFragmentNodes = 10)
            .Build();

        // act
        var result = validator.Validate(ValidationUtils.CreateSchema(), document);

        // assert
        Assert.Single(result.Errors).MatchInlineSnapshot(
            """
            {
              "message": "Maximum allowed repeated fragment nodes were exceeded.",
              "locations": [
                {
                  "line": 3,
                  "column": 18
                }
              ],
              "path": [
                "dog"
              ],
              "extensions": {
                "code": "HC0143"
              }
            }
            """);
    }

    [Fact]
    public void Validate_Should_RejectDocument_When_NestedFragmentsExceedRepeatedFragmentNodes()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            query q0 { ...F }
            query q1 { ...F }
            fragment F on Query { dog { ...D } }
            fragment D on Dog { name }
            """);

        var validator = CreateValidator(
            b => b.ModifyOptions(o => o.MaxAllowedRepeatedFragmentNodes = 16));

        // act
        var result = validator.Validate(ValidationUtils.CreateSchema(), document);

        // assert
        var error = Assert.Single(result.Errors);
        Assert.Equal("Maximum allowed repeated fragment nodes were exceeded.", error.Message);
        Assert.Equal("HC0143", error.Code);
    }

    [Fact]
    public void Validate_Should_AcceptDocument_When_EarlierDocumentExceededRepeatedFragmentNodes()
    {
        // arrange
        var refused = Utf8GraphQLParser.Parse(
            """
            query q0 { ...F }
            query q1 { ...F }
            query q2 { ...F }
            query q3 { ...F }
            fragment F on Query { dog { name } }
            """);

        var accepted = Utf8GraphQLParser.Parse(
            """
            query q0 { ...F }
            query q1 { ...F }
            query q2 { ...F }
            fragment F on Query { dog { name } }
            """);

        var schema = ValidationUtils.CreateSchema();
        var validator = CreateValidator(
            b => b.ModifyOptions(o => o.MaxAllowedRepeatedFragmentNodes = 25));

        // act
        var refusedResult = validator.Validate(schema, refused);
        var acceptedResult = validator.Validate(schema, accepted);

        // assert
        Assert.Single(refusedResult.Errors);
        Assert.Empty(acceptedResult.Errors);
    }

    private static void ExpectValid([StringSyntax("graphql")] string sourceText)
        => ExpectValid(null, null, sourceText);

    private static void ExpectMaxSelectionCountOverflow([StringSyntax("graphql")] string sourceText)
    {
        // arrange
        var schema = ValidationUtils.CreateSchema();
        var validator = CreateValidator();
        var operation = Utf8GraphQLParser.Parse(sourceText);

        // act
        var result = validator.Validate(schema, operation);

        // assert
        Assert.Equal(
            ErrorCodes.Validation.MaxSelectionCountOverflow,
            Assert.Single(result.Errors).Code);
    }

    private static void ExpectValid(
        ISchemaDefinition? schema,
        DocumentValidator? validator,
        [StringSyntax("graphql")] string sourceText)
    {
        // arrange
        schema ??= ValidationUtils.CreateSchema();
        validator ??= CreateValidator();
        var operation = Utf8GraphQLParser.Parse(sourceText);

        // act
        var result = validator.Validate(schema, operation);

        // assert
        Assert.Empty(result.Errors);
    }

    private static void ExpectErrors(
        [StringSyntax("graphql")] string sourceText,
        params Action<IError>[] elementInspectors)
        => ExpectErrors(null, null, sourceText, elementInspectors);

    private static void ExpectErrors(
        ISchemaDefinition? schema,
        DocumentValidator? validator,
        string sourceText,
        params Action<IError>[] elementInspectors)
    {
        // arrange
        schema ??= ValidationUtils.CreateSchema();
        validator ??= CreateValidator();
        var document = Utf8GraphQLParser.Parse(sourceText, new ParserOptions(maxAllowedFields: int.MaxValue));

        // act
        var result = validator.Validate(schema, document);

        // assert
        Assert.NotEmpty(result.Errors);

        if (elementInspectors.Length > 0)
        {
            Assert.Collection(result.Errors, elementInspectors);
        }

        var snapshot = Snapshot.Create();

        foreach (var error in result.Errors)
        {
            snapshot.Add(error);
        }

        snapshot.Match();
    }

    private static DocumentValidator CreateValidator(Action<DocumentValidatorBuilder>? configure = null)
    {
        var builder = DocumentValidatorBuilder.New().AddDefaultRules();
        configure?.Invoke(builder);
        return builder.Build();
    }
}
