using System.Collections;
using HotChocolate.Language;
using HotChocolate.Language.Visitors;
using HotChocolate.Types;
using HotChocolate.Validation.Rules;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Validation;

public sealed class FieldSelectionMergingRuleTests
    : DocumentValidatorVisitorTestBase
{
    public FieldSelectionMergingRuleTests()
        : base(builder => builder.AddRule(
            (_, o) => new OverlappingFieldsCanBeMergedRule(
                o.MaxAllowedFieldMergeComparisons,
                o.EnableCovariantFieldMerging)))
    {
    }

    [Fact]
    public void MergeIdenticalFields()
    {
        ExpectValid(
            """
            {
                dog {
                    ... mergeIdenticalFields
                }
            }

            fragment mergeIdenticalFields on Dog {
                name
                name
            }
            """);
    }

    [Fact]
    public void MergeIdenticalAliasesAndFields()
    {
        ExpectValid(
            """
            {
                dog {
                    ... mergeIdenticalAliasesAndFields
                }
            }

            fragment mergeIdenticalAliasesAndFields on Dog {
                otherName: name
                otherName: name
            }
            """);
    }

    [Fact]
    public void ConflictingBecauseAlias()
    {
        ExpectErrors(
            """
            {
                dog {
                    ... conflictingBecauseAlias
                }
            }

            fragment conflictingBecauseAlias on Dog {
                name: nickname
                name
            }
            """);
    }

    [Fact]
    public void MergeIdenticalFieldsWithIdenticalArgs()
    {
        ExpectValid(
            """
            {
                dog {
                    ... mergeIdenticalFieldsWithIdenticalArgs
                }
            }

            fragment mergeIdenticalFieldsWithIdenticalArgs on Dog {
                doesKnowCommand(dogCommand: SIT)
                doesKnowCommand(dogCommand: SIT)
            }
            """);
    }

    [Fact]
    public void MergeIdenticalFieldsWithIdenticalValues()
    {
        ExpectValid(
            """
            {
                dog {
                    ... mergeIdenticalFieldsWithIdenticalValues
                }
            }

            fragment mergeIdenticalFieldsWithIdenticalValues on Dog {
                doesKnowCommand(dogCommand: $dogCommand)
                doesKnowCommand(dogCommand: $dogCommand)
            }
            """);
    }

    [Fact]
    public void ConflictingArgsOnValues()
    {
        ExpectErrors(
            """
            {
                dog {
                    ... conflictingArgsOnValues
                }
            }

            fragment conflictingArgsOnValues on Dog {
                doesKnowCommand(dogCommand: SIT)
                doesKnowCommand(dogCommand: HEEL)
            }
            """);
    }

    [Fact]
    public void ConflictingArgsValueAndVar()
    {
        ExpectErrors(
            """
            query($dogCommand: DogCommand!) {
                dog {
                    ... conflictingArgsValueAndVar
                }
            }

            fragment conflictingArgsValueAndVar on Dog {
                doesKnowCommand(dogCommand: SIT)
                doesKnowCommand(dogCommand: $dogCommand)
            }
            """);
    }

    [Fact]
    public void ConflictingArgsWithVars()
    {
        ExpectErrors(
            """
            query($varOne: DogCommand! $varTwo: DogCommand!) {
                dog {
                    ... conflictingArgsWithVars
                }
            }

            fragment conflictingArgsWithVars on Dog {
                doesKnowCommand(dogCommand: $varOne)
                doesKnowCommand(dogCommand: $varTwo)
            }
            """);
    }

    [Fact]
    public void DifferingArgs()
    {
        ExpectErrors(
            """
            {
                dog {
                    ... differingArgs
                }
            }

            fragment differingArgs on Dog {
                doesKnowCommand(dogCommand: SIT)
                doesKnowCommand
            }
            """);
    }

    [Fact]
    public void SameResponseNameDifferentFieldName()
    {
        ExpectErrors(
            """
            {
                catOrDog {
                    ... dog
                }
                catOrDog: dogOrHuman {
                    ... dog
                }
            }

            fragment dog on Dog {
                doesKnowCommand
            }
            """);
    }

    [Fact]
    public void SafeDifferingFields()
    {
        ExpectValid(
            """
            {
                catOrDog {
                    ... safeDifferingFields
                }
            }

            fragment safeDifferingFields on Pet {
                ... on Dog {
                    volume: barkVolume
                }
                ... on Cat {
                    volume: meowVolume
                }
            }
            """);
    }

    [Fact]
    public void SafeDifferingArgs()
    {
        ExpectValid(
            """
            {
                dog {
                    ... safeDifferingArgs
                }
            }

            fragment safeDifferingArgs on Pet {
                ... on Dog {
                    doesKnowCommand(dogCommand: SIT)
                }
                ... on Cat {
                    doesKnowCommand(catCommand: JUMP)
                }
            }
            """);
    }

    [Fact]
    public void ConflictingDifferingResponses()
    {
        ExpectErrors(
            """
            {
                dog {
                    ... conflictingDifferingResponses
                }
            }

            fragment conflictingDifferingResponses on Pet {
                ... on Dog {
                    someValue: nickname
                }
                ... on Cat {
                    someValue: meowVolume
                }
            }
            """);
    }

    [Fact]
    public void ShortHandQueryWithNoDuplicateFields()
    {
        ExpectValid(
            """
            {
                __type (type: "Foo") {
                    name
                    fields {
                        name
                        type {
                            name
                        }
                    }
                }
            }
            """);
    }

    [Fact]
    public void Stream_Mergeable()
    {
        ExpectValid(
            """
            {
                __type (type: "Foo") {
                    name
                    fields @stream(initialCount: 1) {
                        type {
                            name
                        }
                    }
                    fields @stream(initialCount: 1) {
                        name
                    }
                }
            }
            """);
    }

    [Fact]
    public void Stream_Argument_Mismatch()
    {
        ExpectErrors(
            """
            {
                __type (type: "Foo") {
                    name
                    fields @stream(initialCount: 1) {
                        type {
                            name
                        }
                    }
                    fields @stream(initialCount: 2) {
                        name
                    }
                }
            }
            """);
    }

    [Fact]
    public void Stream_On_Some_Fields()
    {
        ExpectErrors(
            """
            {
                __type (type: "Foo") {
                    name
                    fields @stream(initialCount: 1) {
                        type {
                            name
                        }
                    }
                    fields {
                        name
                    }
                }
            }
            """);
    }

    [Fact]
    public void ShortHandQueryWithDuplicateFieldInSecondLevelFragment()
    {
        ExpectErrors(
            """
            {
                dog {
                    doesKnowCommand(dogCommand: DOWN)
                    ... FooLevel1
                }
            }

            fragment FooLevel1 on Dog {
                ... FooLevel2
            }

            fragment FooLevel2 on Dog {
                doesKnowCommand(dogCommand: HEEL)
            }
            """);
    }

    [Fact]
    public void ShortHandQueryWithDupMergeableFieldInSecondLevelFragment()
    {
        // arrange
        ExpectValid(
            """
            {
                dog {
                    doesKnowCommand(dogCommand: DOWN)
                    ... FooLevel1
                }
            }

            fragment FooLevel1 on Dog {
                ... FooLevel2
            }

            fragment FooLevel2 on Dog {
                doesKnowCommand(dogCommand: DOWN)
            }
            """);
    }

    [Fact]
    public void TypeNameFieldOnInterfaceIsMergeable()
    {
        // arrange
        ExpectValid(
            """
            {
                dog {
                    ... interfaceFieldSelection
                }
            }

            fragment interfaceFieldSelection on Pet {
                __typename
                __typename
            }
            """);
    }

    [Fact]
    public void TypeNameFieldOnUnionIsMergeable()
    {
        ExpectValid(
            """
            {
                catOrDog {
                    ... interfaceFieldSelection
                }
            }

            fragment interfaceFieldSelection on CatOrDog {
                __typename
                __typename
            }
            """);
    }

    [Fact]
    public void TypeNameFieldOnObjectIsMergeable()
    {
        ExpectValid(
            """
            {
                catOrDog {
                    ... interfaceFieldSelection
                }
            }

            fragment interfaceFieldSelection on Cat {
                __typename
                __typename
            }
            """);
    }

    [Fact]
    public void InvalidFieldsShouldNotRaiseValidationError()
        => ExpectValid(FileResource.Open("InvalidIntrospectionQuery.graphql"));

    [Fact]
    public void UniqueFields()
    {
        ExpectValid(
            """
            {
                catOrDog {
                    ... uniqueFields
                }
            }

            fragment uniqueFields on Dog {
                name
                nickname
            }
            """);
    }

    [Fact]
    public void IdenticalFields()
    {
        ExpectValid(
            """
            {
                catOrDog {
                    ... mergeIdenticalFields
                }
            }

            fragment mergeIdenticalFields on Dog {
                name
                name
            }
            """);
    }

    [Fact]
    public void IdenticalFieldsWithIdenticalArgs()
    {
        ExpectValid(
            """
            {
                catOrDog {
                    ... mergeIdenticalFieldsWithIdenticalArgs
                }
            }

            fragment mergeIdenticalFieldsWithIdenticalArgs on Dog {
                doesKnowCommand(dogCommand: SIT)
                doesKnowCommand(dogCommand: SIT)
            }
            """);
    }

    [Fact]
    public void DifferentArgsWithDifferentAliases()
    {
        ExpectValid(
            """
            {
                catOrDog {
                    ... differentArgsWithDifferentAliases
                }
            }

            fragment differentArgsWithDifferentAliases on Dog {
                knowsSit: doesKnowCommand(dogCommand: SIT)
                knowsDown: doesKnowCommand(dogCommand: DOWN)
            }
            """);
    }

    [Fact]
    public void DifferentDirectivesWithDifferentAliases()
    {
        ExpectValid(
            """
            {
                catOrDog {
                    ... differentDirectivesWithDifferentAliases
                }
            }

            fragment differentDirectivesWithDifferentAliases on Dog {
                nameIfTrue: name @include(if: true)
                nameIfFalse: name @include(if: false)
            }
            """);
    }

    [Fact]
    public void DifferentSkipIncludeDirectivesAccepted()
    {
        ExpectValid(
            """
            {
                catOrDog {
                    ... differentDirectivesWithDifferentAliases
                }
            }

            fragment differentDirectivesWithDifferentAliases on Dog {
                name @include(if: true)
                name @include(if: false)
            }
            """);
    }

    [Fact]
    public void SameAliasesWithDifferentFieldTargets()
    {
        ExpectErrors(
            """
            {
                catOrDog {
                    ... sameAliasesWithDifferentFieldTargets
                }
            }

            fragment sameAliasesWithDifferentFieldTargets on Dog {
                fido: name
                fido: nickname
            }
            """);
    }

    [Fact]
    public void SameAliasesAllowedOnNonOverlappingFields()
    {
        ExpectErrors(
            """
            {
                catOrDog {
                    ... sameAliasesWithDifferentFieldTargets
                }
            }

            fragment sameAliasesWithDifferentFieldTargets on Pet {
                ... on Dog {
                    name
                }
                ... on Cat {
                    name: nickname
                }
            }
            """);
    }

    [Fact]
    public void AliasMaskingDirectFieldAccess()
    {
        ExpectErrors(
            """
            {
                catOrDog {
                    ... aliasMaskingDirectFieldAccess
                }
            }

            fragment aliasMaskingDirectFieldAccess on Dog {
                name: nickname
                name
            }
            """);
    }

    [Fact]
    public void DifferentArgsSecondAddsAnArgument()
    {
        ExpectErrors(
            """
            {
                catOrDog {
                    ... conflictingArgs
                }
            }
            fragment conflictingArgs on Dog {
                doesKnowCommand
                doesKnowCommand(dogCommand: HEEL)
            }
            """);
    }

    [Fact]
    public void DifferentArgsSecondMissingAnArgument()
    {
        ExpectErrors(
            """
            {
                catOrDog {
                    ... conflictingArgs
                }
            }

            fragment conflictingArgs on Dog {
                doesKnowCommand(dogCommand: SIT)
                doesKnowCommand
            }
            """);
    }

    [Fact]
    public void ConflictingArgValues()
    {
        ExpectErrors(
            """
            {
                catOrDog {
                    ... conflictingArgs
                }
            }

            fragment conflictingArgs on Dog {
                doesKnowCommand(dogCommand: SIT)
                doesKnowCommand(dogCommand: HEEL)
            }
            """);
    }

    [Fact]
    public void ConflictingArgNames()
    {
        ExpectErrors(
            """
            {
                ... conflictingArgs
            }

            fragment conflictingArgs on Query {
                field(a: "a")
                field(b: "b")
            }
            """);
    }

    [Fact]
    public void AllowsDifferentArgsWhereNoConflictIsPossible()
    {
        ExpectValid(
            """
            {
                catOrDog {
                    ... conflictingArgs
                }
            }

            fragment conflictingArgs on Pet {
                ... on Dog {
                name(surname: true)
                }
                ... on Cat {
                name
                }
            }
            """);
    }

    [Fact]
    public void EncountersConflictInFragments()
    {
        ExpectErrors(
            """
            {
                ...A
                ...B
            }

            fragment A on Query {
                x: a
            }

            fragment B on Query {
                x: b
            }
            """);
    }

    [Fact]
    public void ReportsEachConflictOnce()
    {
        ExpectErrors(
            """
            {
                f1 {
                    ...A
                    ...B
                }
                f2 {
                    ...B
                    ...A
                }
                f3 {
                    ...A
                    ...B
                    x: c
                }
            }

            fragment A on Query {
                x: a
            }

            fragment B on Query {
                x: b
            }
            """);
    }

    [Fact]
    public void DeepConflict()
    {
        ExpectErrors(
            """
            {
                f1 {
                    x: a
                }
                f1 {
                    x: b
                }
            }
            """);
    }

    [Fact]
    public void DeepConflictWithMultipleIssues()
    {
        ExpectErrors(
            """
            {
                f1 {
                    x: a
                    y: c
                },
                f1 {
                    x: b
                    y: d
                }
            }
            """);
    }

    [Fact]
    public void VeryDeepConflict()
    {
        ExpectErrors(
            """
            {
                f1 {
                    f2 {
                        x: a
                    }
                }
                f1 {
                    f2 {
                        x: b
                    }
                }
            }
            """);
    }

    [Fact]
    public void ReportsDeepConflictToNearestCommonAncestor()
    {
        ExpectErrors(
            """
            {
                f1 {
                    f2 {
                        x: a
                    }
                    f2 {
                        x: b
                    }
                }
                f1 {
                    f2 {
                        y
                    }
                }
            }
            """);
    }

    [Fact]
    public void ReportsDeepConflictToNearestCommonAncestorInFragments()
    {
        ExpectErrors(
            """
            {
                f1 {
                    ...F
                }
                f1 {
                    ...F
                }
            }
            fragment F on Query {
                f2 {
                    f3 {
                        x: a
                    }
                    f3 {
                        x: b
                    }
                }
                f2 {
                    f3 {
                        y
                    }
                }
            }
            """);
    }

    [Fact]
    public void ReportsDeepConflictInNestedFragments()
    {
        ExpectErrors(
            """
            {
                f1 {
                    ...F
                }
                f1 {
                    ...I
                }
            }

            fragment F on Query {
                x: a
                ...G
            }

            fragment G on Query {
                y: c
            }

            fragment I on Query {
                y: d
                ...J
            }

            fragment J on Query {
                x: b
            }
            """);
    }

    [Fact]
    public void ConflictingReturnTypesWhichPotentiallyOverlap()
    {
        ExpectErrors(
            s_testSchema,
            """
            {
                someBox {
                    ...on IntBox {
                        scalar
                    }
                    ...on NonNullStringBox1 {
                        scalar
                    }
                }
            }
            """);
    }

    [Fact]
    public void CompatibleReturnShapesOnDifferentReturnTypes()
    {
        ExpectValid(
            s_testSchema,
            """
            {
                someBox {
                    ... on IntBox {
                        deepBox {
                            unrelatedField
                        }
                    }
                    ... on StringBox {
                        deepBox {
                            unrelatedField
                        }
                    }
                }
            }
            """);
    }

    [Fact]
    public void DisallowsDifferingReturnTypesDespiteNoOverlap()
    {
        ExpectErrors(
            s_testSchema,
            """
            {
                someBox {
                    ... on IntBox {
                        scalar
                    }
                    ... on StringBox {
                        scalar
                    }
                }
            }
            """);
    }

    [Fact]
    public void DisallowsDifferingReturnTypeNullabilityDespiteNoOverlap()
    {
        ExpectErrors(
            s_testSchema,
            """
            {
                someBox {
                    ... on NonNullStringBox1 {
                        scalar
                    }
                    ... on StringBox {
                        scalar
                    }
                }
            }
            """);
    }

    [Fact]
    public void DisallowsDifferingReturnTypeListDespiteNoOverlap()
    {
        ExpectErrors(
            s_testSchema,
            """
            {
                someBox {
                    ... on IntBox {
                        box: listStringBox {
                            scalar
                        }
                    }
                    ... on StringBox {
                        box: stringBox {
                            scalar
                        }
                    }
                }
            }
            """);
    }

    [Fact]
    public void DisallowsDifferingReturnTypeListDespiteNoOverlapReverse()
    {
        ExpectErrors(
            s_testSchema,
            """
            {
                someBox {
                    ... on IntBox {
                        box: stringBox {
                            scalar
                        }
                    }
                    ... on StringBox {
                        box: listStringBox {
                            scalar
                        }
                    }
                }
            }
            """);
    }

    [Fact]
    public void DisallowsDifferingSubfields()
    {
        ExpectErrors(
            s_testSchema,
            """
            {
                someBox {
                    ... on IntBox {
                        box: stringBox {
                            val: scalar
                            val: unrelatedField
                        }
                    }
                    ... on StringBox {
                        box: stringBox {
                            val: scalar
                        }
                    }
                }
            }
            """);
    }

    [Fact]
    public void DisallowsDifferingDeepReturnTypesDespiteNoOverlap()
    {
        ExpectErrors(
            s_testSchema,
            """
            {
                someBox {
                    ... on IntBox {
                        box: stringBox {
                            scalar
                        }
                    }
                    ... on StringBox {
                        box: intBox {
                            scalar
                        }
                    }
                }
            }
            """);
    }

    [Fact]
    public void AllowsNonConflictingOverlappingTypes()
    {
        ExpectValid(
            s_testSchema,
            """
            {
                someBox {
                    ... on IntBox {
                        scalar: unrelatedField
                    }
                    ... on StringBox {
                        scalar
                    }
                }
            }
            """);
    }

    [Fact]
    public void SameWrappedScalarReturnTypes()
    {
        ExpectValid(
            """
            {
                someBox {
                    ...on NonNullStringBox1 {
                        scalar
                    }
                    ...on NonNullStringBox2 {
                        scalar
                    }
                }
            }
            """);
    }

    [Fact]
    public void AllowsInlineFragmentsWithoutTypeCondition()
    {
        ExpectValid(
            s_testSchema,
            """
            {
                a
                ... {
                    a
                }
            }
            """);
    }

    [Fact]
    public void ComparesDeepTypesIncludingList()
    {
        ExpectErrors(
            s_testSchema,
            """
            {
                connection {
                    ...edgeID
                    edges {
                        node {
                            id: name
                        }
                    }
                }
            }

            fragment edgeID on Connection {
                edges {
                    node {
                        id
                    }
                }
            }
            """);
    }

    [Fact]
    public void FindsInvalidCaseEvenWithImmediatelyRecursiveFragment()
    {
        ExpectErrors(
            """
            {
                dogOrHuman {
                    ... sameAliasesWithDifferentFieldTargets
                }
            }

            fragment sameAliasesWithDifferentFieldTargets on Dog {
                ... sameAliasesWithDifferentFieldTargets
                fido: name
                fido: nickname
            }
            """);
    }

    [Fact]
    public void IdenticalInputFieldValuesButDifferentOrdering()
    {
        ExpectValid(
            """
            {
                findDog(complex: { name: "A", owner: "B", child: { owner: "D", name: "C" } }) {
                  name
                }
                ... fragment
            }

            fragment fragment on Query {
                findDog(complex: { owner: "B", name: "A", child: { name: "C", owner: "D" } }) {
                  barks
                }
            }
            """);
    }

    [Fact]
    public void ObjectValueWithNoFields()
    {
        ExpectValid(
            """
            {
                findDog(complex: { }) {
                  name
                }
                ... fragment
            }

            fragment fragment on Query {
                findDog(complex: { }) {
                  barks
                }
            }
            """);
    }

    [Fact]
    public void ConflictingInputFieldValues()
    {
        ExpectErrors(
            """
            {
                findDog(complex: { name: "A", owner: "B" }) {
                  name
                }
                ... fragment
            }

            fragment fragment on Query {
                findDog(complex: { owner: "OTHER", name: "A" }) {
                  barks
                }
            }
            """);
    }

    [Fact]
    public void ConflictingNestedInputFieldValues()
    {
        ExpectErrors(
            """
            {
                findDog(complex: { name: "A", owner: "B", child: { owner: "D", name: "C" } }) {
                  name
                }
                ... fragment
            }

            fragment fragment on Query {
                findDog(complex: { owner: "B", name: "A", child: { name: "C", owner: "OTHER" } }) {
                  barks
                }
            }
            """);
    }

    [Fact]
    public void IdenticalInputFieldListValuesButDifferentOrdering()
    {
        ExpectValid(
            """
            {
                findDog3(complexList: [
                  { name: "A", owner: "B", childList: [{ name: "A1", owner: "B1" }, { owner: "C1", name: "D1" }] },
                  { owner: "C", name: "D", childList: [{ name: "A1", owner: "B1" }, { owner: "C1", name: "D1" }] }]) {
                  name
                }
                findDog3(complexList: [
                  { owner: "B", name: "A", childList: [{ owner: "B1", name: "A1" }, { name: "D1", owner: "C1" }] },
                  { name: "D", owner: "C", childList: [{ owner: "B1", name: "A1" }, { name: "D1", owner: "C1" }] }]) {
                  barks
                }
            }
            """);
    }

    [Fact]
    public void ConflictingInputFieldListValues()
    {
        ExpectErrors(
            """
            {
                findDog3(complexList: [{ name: "A", owner: "B" }, { owner: "C", name: "D" }]) {
                  name
                }
                findDog3(complexList: [{ owner: "B", name: "A" }, { name: "OTHER", owner: "C" }]) {
                  barks
                }
            }
            """);
    }

    [Fact]
    public void ConflictingNestedInputFieldListValues()
    {
        ExpectErrors(
            """
            {
                findDog3(complexList: [
                  { name: "A", owner: "B", childList: [{ name: "A1", owner: "B1" }, { owner: "C1", name: "D1" }] },
                  { owner: "C", name: "D", childList: [{ name: "A1", owner: "B1" }, { owner: "C1", name: "D1" }] }]) {
                  name
                }
                findDog3(complexList: [
                  { owner: "B", name: "A", childList: [{ owner: "B1", name: "A1" }, { name: "D1", owner: "C1" }] },
                  { name: "D", owner: "C", childList: [{ owner: "B1", name: "A1" }, { name: "D1", owner: "OTHER" }] }]) {
                  barks
                }
            }
            """);
    }

    private static readonly ISchemaDefinition s_testSchema =
        SchemaBuilder.New()
            .AddDocumentFromString(
                """
                interface SomeBox {
                    deepBox: SomeBox
                    unrelatedField: String
                }

                type StringBox implements SomeBox {
                    scalar: String
                    deepBox: StringBox
                    unrelatedField: String
                    listStringBox: [StringBox]
                    stringBox: StringBox
                    intBox: IntBox
                }

                type IntBox implements SomeBox {
                    scalar: Int
                    deepBox: IntBox
                    unrelatedField: String
                    listStringBox: [StringBox]
                    stringBox: StringBox
                    intBox: IntBox
                }

                interface NonNullStringBox1 {
                    scalar: String!
                }

                type NonNullStringBox1Impl implements SomeBox & NonNullStringBox1 {
                    scalar: String!
                    unrelatedField: String
                    deepBox: SomeBox
                }

                interface NonNullStringBox2 {
                    scalar: String!
                }

                type NonNullStringBox2Impl implements SomeBox & NonNullStringBox2 {
                    scalar: String!
                    unrelatedField: String
                    deepBox: SomeBox
                }

                type Connection {
                    edges: [Edge]
                }

                type Edge {
                    node: Node
                }

                type Node {
                    id: ID
                    name: String
                }

                type Query {
                    someBox: SomeBox
                    connection: Connection
                    a: String
                    d: String
                    y: String
                }
                """)
            .AddResolver("StringBox", "deepBox", () => "")
            .AddResolver("StringBox", "intBox", () => "")
            .AddResolver("StringBox", "listStringBox", () => "")
            .AddResolver("StringBox", "scalar", () => "")
            .AddResolver("StringBox", "stringBox", () => "")
            .AddResolver("StringBox", "unrelatedField", () => "")
            .AddResolver("IntBox", "deepBox", () => "")
            .AddResolver("IntBox", "intBox", () => "")
            .AddResolver("IntBox", "listStringBox", () => "")
            .AddResolver("IntBox", "scalar", () => "")
            .AddResolver("IntBox", "stringBox", () => "")
            .AddResolver("IntBox", "unrelatedField", () => "")
            .AddResolver("NonNullStringBox1Impl", "deepBox", () => "")
            .AddResolver("NonNullStringBox1Impl", "scalar", () => "")
            .AddResolver("NonNullStringBox1Impl", "unrelatedField", () => "")
            .AddResolver("NonNullStringBox2Impl", "deepBox", () => "")
            .AddResolver("NonNullStringBox2Impl", "scalar", () => "")
            .AddResolver("NonNullStringBox2Impl", "unrelatedField", () => "")
            .AddResolver("Connection", "edges", () => "")
            .AddResolver("Edge", "node", () => "")
            .AddResolver("Node", "id", () => "")
            .AddResolver("Node", "name", () => "")
            .AddResolver("Query", "connection", () => "")
            .AddResolver("Query", "someBox", () => "")
            .AddResolver("Query", "a", () => "")
            .AddResolver("Query", "d", () => "")
            .AddResolver("Query", "y", () => "")
            .AddType(new AnyType())
            .Create();

    [Fact]
    public void Budget_Exceeded_With_Many_Inline_Fragments()
    {
        // arrange - low budget to trigger exhaustion
        var rule = new OverlappingFieldsCanBeMergedRule(
            maxAllowedFieldMergeComparisons: 50,
            enableCovariantFieldMerging: false);
        var fragments = string.Concat(Enumerable.Repeat("... on Dog { name }\n", 100));
        var query = $$"""
            {
                dog {
                    {{fragments}}
                }
            }
            """;
        var document = Utf8GraphQLParser.Parse(query);
        var context = ValidationUtils.CreateContext(document);

        // act
        rule.Validate(context, document);

        // assert
        Assert.NotEmpty(context.Errors);
        Assert.Contains(
            context.Errors,
            e => e.Code == ErrorCodes.Validation.BudgetExceeded);
        Assert.True(context.FatalErrorDetected);
    }

    [Fact]
    public void Budget_Not_Exceeded_With_Higher_Limit()
    {
        // arrange - high budget, same query should pass
        var rule = new OverlappingFieldsCanBeMergedRule(
            maxAllowedFieldMergeComparisons: 100_000,
            enableCovariantFieldMerging: false);
        var fragments = string.Concat(Enumerable.Repeat("... on Dog { name }\n", 100));
        var query = $$"""
            {
                dog {
                    {{fragments}}
                }
            }
            """;
        var document = Utf8GraphQLParser.Parse(query);
        var context = ValidationUtils.CreateContext(document);

        // act
        rule.Validate(context, document);

        // assert
        Assert.Empty(context.Errors);
        Assert.False(context.FatalErrorDetected);
    }

    [Fact]
    public void Validate_Should_NotReportError_When_ManyArgumentsAreInDifferentOrder()
    {
        // arrange
        var rule = new OverlappingFieldsCanBeMergedRule(
            maxAllowedFieldMergeComparisons: 100_000,
            enableCovariantFieldMerging: false);
        var ascending = string.Concat(Enumerable.Range(0, 12).Select(i => $"a{i:00}: 0 "));
        var descending = string.Concat(Enumerable.Range(0, 12).Reverse().Select(i => $"a{i:00}: 0 "));
        var document = Utf8GraphQLParser.Parse(
            $$"""{ x: __typename({{ascending}}) x: __typename({{descending}}) }""");
        var context = ValidationUtils.CreateContext(document);

        // act
        rule.Validate(context, document);

        // assert
        Assert.Empty(context.Errors);
    }

    [Fact]
    public void Validate_Should_ReportError_When_ManyArgumentsDifferInOneValue()
    {
        // arrange
        var rule = new OverlappingFieldsCanBeMergedRule(
            maxAllowedFieldMergeComparisons: 100_000,
            enableCovariantFieldMerging: false);
        var first = string.Concat(Enumerable.Range(0, 12).Select(i => $"a{i:00}: 0 "));
        var second = string.Concat(Enumerable.Range(0, 12).Select(i => $"a{i:00}: {(i == 7 ? 1 : 0)} "));
        var document = Utf8GraphQLParser.Parse(
            $$"""{ x: __typename({{first}}) x: __typename({{second}}) }""");
        var context = ValidationUtils.CreateContext(document);

        // act
        rule.Validate(context, document);

        // assert
        var error = Assert.Single(context.Errors);
        Assert.Equal(
            "Fields `x` conflict because they have differing arguments. "
            + "Use different aliases on the fields to fetch both if this was intentional. ",
            error.Message);
    }

    [Fact]
    public void Default_Budget_Allows_Normal_Queries()
    {
        // arrange - default constructor (100,000 budget)
        var rule = new OverlappingFieldsCanBeMergedRule(
            maxAllowedFieldMergeComparisons: 100_000,
            enableCovariantFieldMerging: false);
        var document = Utf8GraphQLParser.Parse(
            """
            {
                dog {
                    name
                    ... on Dog { name nickname }
                    ... on Dog { name }
                }
            }
            """);
        var context = ValidationUtils.CreateContext(document);

        // act
        rule.Validate(context, document);

        // assert
        Assert.Empty(context.Errors);
        Assert.False(context.FatalErrorDetected);
    }

    [Fact]
    public void Validate_Should_MergeSiblingImplementationFields_When_CovariantMergingEnabled()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {
                someBox {
                    ... on NonNullStringBox1 {
                        scalar
                    }
                    ... on StringBox {
                        scalar
                    }
                }
            }
            """);
        var context = ValidationUtils.CreateContext(document, s_testSchema);

        // act
        s_covariantRule.Validate(context, document);

        // assert
        Assert.Empty(context.Errors);
    }

    [Fact]
    public void Validate_Should_MergeInterfaceAndObjectFields_When_CovariantMergingEnabled()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {
                requiredItem {
                    ... ItemLabel
                    label
                }
            }

            fragment ItemLabel on Item {
                label
            }
            """);
        var context = ValidationUtils.CreateContext(document, s_covariantSchema);

        // act
        s_covariantRule.Validate(context, document);

        // assert
        Assert.Empty(context.Errors);
    }

    [Fact]
    public void Validate_Should_MergeUnionMemberFields_When_CovariantMergingEnabled()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {
                resource {
                    ... on OptionalResource {
                        link
                    }
                    ... on RequiredResource {
                        link
                    }
                }
            }
            """);
        var context = ValidationUtils.CreateContext(document, s_covariantSchema);

        // act
        s_covariantRule.Validate(context, document);

        // assert
        Assert.Empty(context.Errors);
    }

    [Fact]
    public void Validate_Should_MergeCovariantListFields_When_CovariantMergingEnabled()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {
                item {
                    ... on OptionalItem {
                        tags
                    }
                    ... on RequiredItem {
                        tags
                    }
                }
            }
            """);
        var context = ValidationUtils.CreateContext(document, s_covariantSchema);

        // act
        s_covariantRule.Validate(context, document);

        // assert
        Assert.Empty(context.Errors);
    }

    [Fact]
    public void Validate_Should_MergeNestedCovariantFields_When_CovariantMergingEnabled()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {
                item {
                    ... on OptionalItem {
                        child {
                            label
                        }
                    }
                    ... on RequiredItem {
                        child {
                            label
                        }
                    }
                }
            }
            """);
        var context = ValidationUtils.CreateContext(document, s_covariantSchema);

        // act
        s_covariantRule.Validate(context, document);

        // assert
        Assert.Empty(context.Errors);
    }

    [Fact]
    public void Validate_Should_RejectListAndNonListFields_When_CovariantMergingEnabled()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {
                someBox {
                    ... on IntBox {
                        box: listStringBox {
                            scalar
                        }
                    }
                    ... on StringBox {
                        box: stringBox {
                            scalar
                        }
                    }
                }
            }
            """);
        var context = ValidationUtils.CreateContext(document, s_testSchema);

        // act
        s_covariantRule.Validate(context, document);

        // assert
        Assert.Equal(
            "Fields `stringBox` conflict because they return conflicting types `[StringBox]` "
            + "and `StringBox`. Use different aliases on the fields to fetch both if this was "
            + "intentional.",
            Assert.Single(context.Errors).Message);
    }

    [Fact]
    public void Validate_Should_RejectDifferentNamedTypes_When_CovariantMergingEnabled()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {
                someBox {
                    ... on IntBox {
                        scalar
                    }
                    ... on StringBox {
                        scalar
                    }
                }
            }
            """);
        var context = ValidationUtils.CreateContext(document, s_testSchema);

        // act
        s_covariantRule.Validate(context, document);

        // assert
        Assert.Equal(
            "Fields `scalar` conflict because they return conflicting types `Int` and `String`. "
            + "Use different aliases on the fields to fetch both if this was intentional.",
            Assert.Single(context.Errors).Message);
    }

    [Fact]
    public void Validate_Should_RejectDocument_When_OperationsShareRootFragmentWithLargeList()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            query q0 { ...F }
            query q1 { ...F }
            query q2 { ...F }
            fragment F on Query {
                arguments {
                    booleanListArgField(booleanListArg: [
                        true true true true true true true true true true
                        true true true true true true true true true true
                    ])
                }
            }
            """);

        var validator = DocumentValidatorBuilder.New()
            .AddFieldRules()
            .ModifyOptions(o => o.MaxAllowedRepeatedFragmentNodes = 50)
            .Build();

        // act
        var result = validator.Validate(ValidationUtils.CreateSchema(), document);

        // assert
        var error = Assert.Single(result.Errors);
        Assert.Equal("Maximum allowed repeated fragment nodes were exceeded.", error.Message);
        Assert.Equal("HC0143", error.Code);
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
            fragment D on Dog { name nickname barkVolume }
            """);

        var validator = DocumentValidatorBuilder.New()
            .AddFieldRules()
            .ModifyOptions(o => o.MaxAllowedRepeatedFragmentNodes = 15)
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
              "extensions": {
                "code": "HC0143"
              }
            }
            """);
    }

    [Fact]
    public void Validate_Should_ReportOnlyOverflow_When_OverflowingOperationHasConflict()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            query q0 { dog { ...D } }
            query q1 { dog { ...D } }
            query q2 { dog { x: name x: barkVolume } other: dog { ...D } }
            fragment D on Dog { name nickname barkVolume }
            """);

        var validator = DocumentValidatorBuilder.New()
            .AddFieldRules()
            .ModifyOptions(o => o.MaxAllowedRepeatedFragmentNodes = 15)
            .Build();

        // act
        var result = validator.Validate(ValidationUtils.CreateSchema(), document);

        // assert
        var error = Assert.Single(result.Errors);
        Assert.Equal("Maximum allowed repeated fragment nodes were exceeded.", error.Message);
        Assert.Equal("HC0143", error.Code);
    }

    [Fact]
    public void Validate_Should_AcceptDocument_When_OneOperationCollectsFragmentBelowSeveralFields()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            { a: dog { ...D } b: dog { ...D } c: dog { ...D } }
            fragment D on Dog { name nickname barkVolume }
            """);

        var validator = DocumentValidatorBuilder.New()
            .AddFieldRules()
            .ModifyOptions(o => o.MaxAllowedRepeatedFragmentNodes = 15)
            .Build();

        // act
        var result = validator.Validate(ValidationUtils.CreateSchema(), document);

        // assert
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Validate_Should_NotReadListItemsPerSpread_When_FragmentIsSpreadBelowManyFields()
    {
        // arrange
        static string Build(int count)
        {
            var fields = string.Concat(
                Enumerable.Range(0, count).Select(i => $$"""a{{i}}: arguments { ...list } """));

            return
                $$"""
                { {{fields}} }

                fragment list on Arguments {
                    booleanListArgField(booleanListArg: [true, false, true])
                }
                """;
        }

        // act
        var (readsWithTwo, errorsWithTwo) = CountListItemReads(Build(count: 2));
        var (readsWithTwenty, errorsWithTwenty) = CountListItemReads(Build(count: 20));

        // assert
        Assert.Empty(errorsWithTwo);
        Assert.Empty(errorsWithTwenty);
        Assert.Equal(readsWithTwo, readsWithTwenty);
    }

    [Fact]
    public void Validate_Should_NotReadListItemsPerLevel_When_FieldIsNestedBelowManyFields()
    {
        // arrange
        static string Build(int depth)
        {
            var opening = string.Concat(Enumerable.Repeat("{ relatives ", depth));
            var closing = string.Concat(Enumerable.Repeat("} ", depth));

            return
                $$"""
                { human {{opening}} { name(filter: [true, false, true]) } {{closing}} }
                """;
        }

        // act
        var (readsWithTwo, errorsWithTwo) = CountListItemReads(Build(depth: 2));
        var (readsWithTwenty, errorsWithTwenty) = CountListItemReads(Build(depth: 20));

        // assert
        Assert.Empty(errorsWithTwo);
        Assert.Empty(errorsWithTwenty);
        Assert.Equal(readsWithTwo, readsWithTwenty);
    }

    [Fact]
    public void Validate_Should_NotReadListItemsPerOperation_When_OperationsSelectTheSameField()
    {
        // arrange
        static string Build(int count)
        {
            const string selection =
                "{ arguments { booleanListArgField(booleanListArg: [true, false, true]) } }";

            return string.Concat(
                Enumerable.Range(0, count).Select(i => $"query q{i} {selection}\n"));
        }

        // act
        var (readsWithTwo, errorsWithTwo) = CountListItemReads(Build(count: 2));
        var (readsWithTwenty, errorsWithTwenty) = CountListItemReads(Build(count: 20));

        // assert
        Assert.Empty(errorsWithTwo);
        Assert.Empty(errorsWithTwenty);
        Assert.Equal(readsWithTwo, readsWithTwenty);
    }

    [Fact]
    public void Validate_Should_ReportConflictOnce_When_FragmentIsSpreadBelowManyFields()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {
                a: dog { ...D }
                b: dog { ...D }
                c: dog { ...D }
                d: dog { ...D }
            }

            fragment D on Dog {
                name
                name: nickname
            }
            """);
        var context = ValidationUtils.CreateContext(document);

        // act
        s_rule.Validate(context, document);

        // assert
        Assert.Equal(
            "Fields `nickname` conflict because they return conflicting types `String!` "
            + "and `String`. Use different aliases on the fields to fetch both if this was "
            + "intentional.",
            Assert.Single(context.Errors).Message);
    }

    [Fact]
    public void Validate_Should_NotReportError_When_OperationsSelectEqualFields()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            query q0 { arguments { booleanListArgField(booleanListArg: [true, false]) } }
            query q1 { arguments { booleanListArgField(booleanListArg: [true, false]) } }
            """);
        var context = ValidationUtils.CreateContext(document);

        // act
        s_rule.Validate(context, document);

        // assert
        Assert.Empty(context.Errors);
    }

    private static readonly OverlappingFieldsCanBeMergedRule s_covariantRule =
        new(
            maxAllowedFieldMergeComparisons: 100_000,
            enableCovariantFieldMerging: true);

    private static readonly ISchemaDefinition s_covariantSchema =
        SchemaBuilder.New()
            .AddDocumentFromString(
                """
                interface Item {
                    label: String
                    tags: [String]
                    child: Item
                }

                type OptionalItem implements Item {
                    label: String
                    tags: [String]
                    child: Item
                }

                type RequiredItem implements Item {
                    label: String!
                    tags: [String!]!
                    child: RequiredItem!
                }

                type OptionalResource {
                    link: String
                }

                type RequiredResource {
                    link: String!
                }

                union Resource = OptionalResource | RequiredResource

                type Query {
                    item: Item
                    requiredItem: RequiredItem
                    resource: Resource
                }
                """)
            .Use(_ => _ => default)
            .Create();

    private static readonly OverlappingFieldsCanBeMergedRule s_rule =
        new(
            maxAllowedFieldMergeComparisons: 100_000,
            enableCovariantFieldMerging: false);

    private static (int Reads, IReadOnlyList<IError> Errors) CountListItemReads(string source)
    {
        var document = Utf8GraphQLParser.Parse(source);
        var countingLists = new List<CountingList>();
        var rewriter = SyntaxRewriter.Create(
            node =>
            {
                if (node is ListValueNode list)
                {
                    var items = new CountingList(list.Items);
                    countingLists.Add(items);

                    return new ListValueNode(list.Location, items);
                }

                return node;
            });
        var rewritten = rewriter.Rewrite(document)!;
        var context = ValidationUtils.CreateContext(rewritten);

        s_rule.Validate(context, rewritten);

        return (countingLists.Sum(t => t.Reads), context.Errors);
    }

    private sealed class CountingList(IReadOnlyList<IValueNode> items)
        : IReadOnlyList<IValueNode>
    {
        public int Reads { get; private set; }

        public int Count => items.Count;

        public IValueNode this[int index]
        {
            get
            {
                Reads++;

                return items[index];
            }
        }

        public IEnumerator<IValueNode> GetEnumerator()
        {
            foreach (var item in items)
            {
                Reads++;
                yield return item;
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
