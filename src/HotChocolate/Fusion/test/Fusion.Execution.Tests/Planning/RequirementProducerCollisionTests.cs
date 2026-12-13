using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Types.Mutable.Serialization;
using HotChocolate.Validation;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion.Planning;

public class RequirementProducerCollisionTests : FusionTestBase
{
    private const string ProducerSchema = """
        # name: a
        type Query {
            profile: Profile
        }

        type Profile {
            id: ID! @shareable
            name(short: Boolean!): String
            otherName: String
            details: Details
        }

        type Details {
            name(short: Boolean!): String
        }
        """;
    private const string FallbackMap = "name(short: true) ?? name(short: false)";

    [Fact]
    public void Plan_Should_SeparateVariants_When_OnlyRequirementsConflict()
    {
        // arrange
        var schema = ComposeProfileSchema(FallbackMap);

        // act
        var plan = PlanOperation(schema, "{ profile { display } }");

        // assert
        AssertProducer(plan,
            "{ id name(short: true) fusion__requirement_name_0: name(short: false) }",
            "{ display id @fusion__requirement name(short: true) @fusion__requirement fusion__requirement_name_0: name(short: false) @fusion__requirement }");
        var requirement = GetDisplayRequirement(plan);
        Assert.Equal(FallbackMap, requirement.Map.ToString());
        Assert.Null(requirement.InternalAlias);
    }

    [Fact]
    public void Plan_Should_ReuseClientKey_When_AClientVariantMatches()
    {
        // arrange
        var schema = ComposeProfileSchema(FallbackMap);

        // act
        var plan = PlanOperation(schema, "{ profile { name(short: false) display } }");

        // assert
        AssertProducer(plan,
            "{ name(short: false) id fusion__requirement_name_0: name(short: true) }",
            "{ name(short: false) name(short: false) @fusion__requirement display id @fusion__requirement fusion__requirement_name_0: name(short: true) @fusion__requirement }");
    }

    [Fact]
    public void Plan_Should_ReuseAliasedVariant_When_RequirementRepeatsItsKey()
    {
        // arrange
        var schema = ComposeProfileSchema(FallbackMap + " ?? name(short: false)");

        // act
        var plan = PlanOperation(schema, "{ profile { display } }");

        // assert
        AssertProducer(plan,
            "{ id name(short: true) fusion__requirement_name_0: name(short: false) }",
            "{ display id @fusion__requirement name(short: true) @fusion__requirement fusion__requirement_name_0: name(short: false) @fusion__requirement }");
    }

    [Fact]
    public void Plan_Should_PreserveSiblingKey_When_AnUnrelatedFieldIsSelected()
    {
        // arrange
        var schema = ComposeProfileSchema(FallbackMap);

        // act
        var plan = PlanOperation(schema, "{ profile { sibling: otherName display } }");

        // assert
        AssertProducer(plan,
            "{ sibling: otherName id name(short: true) fusion__requirement_name_0: name(short: false) }",
            "{ sibling: otherName display id @fusion__requirement name(short: true) @fusion__requirement fusion__requirement_name_0: name(short: false) @fusion__requirement }");
    }

    [Fact]
    public void Plan_Should_PreserveClientAlias_When_ItMatchesAGeneratedKey()
    {
        // arrange
        var schema = ComposeProfileSchema(FallbackMap);

        // act
        var plan = PlanOperation(schema, "{ profile { fusion__requirement_name_0: otherName display } }");

        // assert
        AssertProducer(plan,
            "{ fusion__requirement_name_0: otherName id name(short: true) fusion__requirement_name_1: name(short: false) }",
            "{ fusion__requirement_name_0: otherName display id @fusion__requirement name(short: true) @fusion__requirement fusion__requirement_name_1: name(short: false) @fusion__requirement }");
    }

    [Fact]
    public void Plan_Should_SeparateVariants_When_RequirementsShareANestedParent()
    {
        // arrange
        var schema = ComposeProfileSchema("details.name(short: true) ?? details.name(short: false)");

        // act
        var plan = PlanOperation(schema, "{ profile { display } }");

        // assert
        AssertProducer(plan,
            "{ id details { name(short: true) fusion__requirement_name_0: name(short: false) } }",
            "{ display id @fusion__requirement details @fusion__requirement { name(short: true) @fusion__requirement fusion__requirement_name_0: name(short: false) @fusion__requirement } }");
    }

    [Fact]
    public void Plan_Should_SeparateVariants_When_DifferentFieldsRequireThem()
    {
        // arrange
        var schema = ComposeProfileSchema("name(short: true)");

        // act
        var plan = PlanOperation(schema, "{ profile { display fullDisplay } }");

        // assert
        AssertProducer(plan,
            "{ id name(short: false) fusion__requirement_name_0: name(short: true) }",
            "{ display fullDisplay id @fusion__requirement name(short: false) @fusion__requirement fusion__requirement_name_0: name(short: true) @fusion__requirement }");
    }

    [Fact]
    public void Plan_Should_ReuseGeneratedKey_When_AnAncestorUsesIt()
    {
        // arrange
        var schema = ComposeProfileSchema("name(short: true)");

        // act
        var plan = PlanOperation(schema,
            "{ fusion__requirement_name_0: profile { name(short: false) display } }");

        // assert
        AssertProducer(plan,
            "{ name(short: false) id fusion__requirement_name_0: name(short: true) }",
            "{ name(short: false) display id @fusion__requirement fusion__requirement_name_0: name(short: true) @fusion__requirement }");
    }

    [Fact]
    public void Plan_Should_ReplaceReusedAlias_When_TheLocalParentUsesIt()
    {
        // arrange
        var schema = ComposeProfileSchema("name(short: true)");

        // act
        var plan = PlanOperation(schema,
            """
            {
                second: profile { name(short: false) display fusion__requirement_name_0: otherName }
                first: profile { name(short: false) display }
            }
            """);

        // assert
        AssertProducer(plan,
            "{ second: profile { name(short: false) fusion__requirement_name_0: otherName id fusion__requirement_name_1: name(short: true) } first: profile { name(short: false) id fusion__requirement_name_0: name(short: true) } }",
            "{ second: profile { name(short: false) display fusion__requirement_name_0: otherName id @fusion__requirement fusion__requirement_name_1: name(short: true) @fusion__requirement } first: profile { name(short: false) display id @fusion__requirement fusion__requirement_name_0: name(short: true) @fusion__requirement } }",
            compareRoot: true);
    }

    [Fact]
    public void Plan_Should_SeparateVariants_When_RequirementsShareATypeCondition()
    {
        // arrange
        const string map = "profile<AdminAccount>.name(short: true) ?? profile<AdminAccount>.name(short: false)";
        const string producerSchema = """
            # name: a
            type Query { user: User }
            type User { id: ID! @shareable profile: Profile }
            interface Profile { id: ID! }
            type AdminAccount implements Profile { id: ID! name(short: Boolean!): String }
            type GuestAccount implements Profile { id: ID! }
            """;
        var schema = ComposeSchema(producerSchema, $$"""
            # name: b
            type Query { userById(id: ID!): User @lookup @internal }
            type User {
                id: ID! @shareable
                profile: Profile @external
                display(value: String @require(field: "{{map}}")): String
            }
            interface Profile { id: ID! }
            type AdminAccount implements Profile { id: ID! @external name(short: Boolean!): String @external }
            type GuestAccount implements Profile { id: ID! @external }
            """);

        // act
        var plan = PlanOperation(schema, "{ user { display } }");

        // assert
        AssertProducer(plan,
            "{ id profile { __typename ... on AdminAccount { name(short: true) } ... on AdminAccount { fusion__requirement_name_0: name(short: false) } } }",
            "{ display id @fusion__requirement profile @fusion__requirement { __typename @fusion__requirement ... on AdminAccount { name(short: true) @fusion__requirement fusion__requirement_name_0: name(short: false) @fusion__requirement } } }",
            producerSchema);
        Assert.Equal(map, GetDisplayRequirement(plan).Map.ToString());
    }

    private static void AssertProducer(
        OperationPlan plan,
        string expectedProducer,
        string expectedCompiled,
        string producerSchema = ProducerSchema,
        bool compareRoot = false)
    {
        var producer = plan.AllNodes.OfType<OperationExecutionNode>().Single(n => n.SchemaName == "a");
        var document = Utf8GraphQLParser.Parse(producer.Operation.Value.Span);
        var sourceSchema = SchemaParser.Parse("directive @shareable on FIELD_DEFINITION\n" + producerSchema);
        var validator = DocumentValidatorBuilder.New().AddDefaultRules().Build();

        Assert.Empty(validator.Validate(sourceSchema, document).Errors);
        var producerOperation = document.Definitions.OfType<OperationDefinitionNode>().Single();
        var compiledOperation = plan.Operation.Definition;
        (compareRoot ? producerOperation.SelectionSet : GetProfileSelections(producerOperation))
            .ToString(indented: false).MatchInlineSnapshot(expectedProducer);
        (compareRoot ? compiledOperation.SelectionSet : GetProfileSelections(compiledOperation))
            .ToString(indented: false).MatchInlineSnapshot(expectedCompiled);
    }

    private static SelectionSetNode GetProfileSelections(OperationDefinitionNode operation)
        => operation.SelectionSet.Selections.OfType<FieldNode>().Single().SelectionSet!;

    private static OperationRequirement GetDisplayRequirement(OperationPlan plan)
        => ExtendedRequirementAliasTests.GetDisplayRequirement(
            plan.AllNodes.OfType<OperationExecutionNode>().Single(n => n.SchemaName == "b"));

    private static FusionSchemaDefinition ComposeProfileSchema(string map)
        => ComposeSchema(
            ProducerSchema,
            $$"""
            # name: b
            type Query {
                profileById(id: ID!): Profile @lookup @internal
            }

            type Profile {
                id: ID! @shareable
                display(value: String @require(field: "{{map}}")): String
                fullDisplay(value: String @require(field: "name(short: false)")): String
            }
            """);
}
