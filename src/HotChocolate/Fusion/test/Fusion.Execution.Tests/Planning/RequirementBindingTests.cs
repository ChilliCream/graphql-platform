using System.Text;
using System.Text.Json;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Execution.Errors;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Execution.Results;
using FieldSelectionMapParser = HotChocolate.Fusion.Language.FieldSelectionMapParser;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using Microsoft.Extensions.ObjectPool;

namespace HotChocolate.Fusion.Planning;

public sealed class RequirementBindingTests : FusionTestBase
{
    [Fact]
    public void Plan_Should_ProjectRequiredValue_When_ApolloReadIsNested()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            extend schema @link(url: "https://specs.apollo.dev/federation/v2.11", import: ["@key"])
            type Query { profile: Profile }
            type Profile @key(fields: "id") { id: ID! details: Details }
            type Details { name(short: Boolean!): String }
            """,
            """
            # name: b
            extend schema @link(url: "https://specs.apollo.dev/federation/v2.11", import: ["@key", "@external", "@requires"])
            type Profile @key(fields: "id") {
                id: ID!
                details: Details @external
                display: String @requires(fields: "details { name(short: true) }")
            }
            type Details { name(short: Boolean!): String @external }
            """);
        var plan = PlanOperation(schema, "{ profile { details { name(short: false) } display } }");

        // act
        var fresh = Project(plan);
        var parsed = Project(RoundTrip(schema, plan));

        // assert
        fresh.MatchInlineSnapshot("""{"representations":[{"__typename":"Profile","id":"p1","details":{"name":"true-value"}}]}""");
        Assert.Equal(fresh, parsed);

        string Project(OperationPlan operationPlan)
        {
            var producer = operationPlan.RootNodes.OfType<OperationExecutionNode>().Single();
            var consumer = operationPlan.AllNodes.OfType<ApolloOperationExecutionNode>().Single();
            var required = consumer.GetRequirementsArray();
            using var resultArena = new MemoryArena();
            using var sourceArena = new MemoryArena();
            using var store = new FetchResultStore();
            store.Initialize(resultArena, schema, DefaultErrorHandler.Default, operationPlan.Operation,
                ErrorHandlingMode.Propagate, includeFlags: default, deferFlags: default, pathSegmentLocalPoolCapacity: 16);
            var payload = """{"data":{"profile":{"id":"p1","details":{"name":"false-value","fusion__requirement_name_0":"true-value"}}}}"""u8.ToArray();
            var result = SourceResultDocument.Parse(sourceArena, payload, payload.Length);
            Assert.True(store.AddPartialResults(SelectionPath.Root, [new SourceSchemaResult(CompactPath.Root, result)],
                producer.ResultSelectionSet, containsErrors: false));
            var values = store.CreateRepresentationVariableValue(consumer.Target, [], required.AsSpan(),
                consumer.Lookup.RepresentationShape, consumer.Lookup.EntityTypeName, "representations");
            using var json = JsonDocument.Parse(values.Value.AsSequence());
            return JsonSerializer.Serialize(json.RootElement);
        }
    }

    [Theory]
    [InlineData("id", false, "name", "fusion__requirement_name_0")]
    [InlineData("name(short: false)", false, "fusion__requirement_name_0", "name")]
    [InlineData("id", true, "name", "fusion__requirement_name_0")]
    [InlineData("name(short: false)", true, "fusion__requirement_name_0", "name")]
    public void Plan_Should_RetainBothLogicalReads_When_ArgumentsDiffer(string siblings, bool deferred, string first, string second)
    {
        // arrange
        const string map = "name(short: true) ?? name(short: false) ?? name(short: true)";
        var schema = ExtendedRequirementAliasTests.ComposeProfileSchema(map, "String");
        var display = deferred ? "... @defer { display }" : "display";
        var plan = PlanOperation(schema, $"{{ other: profile {{ id }} profile {{ {siblings} {display} }} }}");

        // act
        var parsed = RoundTrip(schema, plan);
        var freshReads = Inspect(plan);
        var parsedReads = Inspect(parsed);

        // assert
        Assert.Equal((map, null, $"{{ {(first == "name" ? "" : first + ": ")}name(short: true) {(second == "name" ? "" : second + ": ")}name(short: false) {(first == "name" ? "" : first + ": ")}name(short: true) }}"), freshReads);
        Assert.Equal(freshReads, parsedReads);

        (string, string?, string) Inspect(OperationPlan operationPlan)
        {
            var nodes = deferred ? operationPlan.IncrementalPlans.Single().AllNodes : operationPlan.AllNodes;
            var requirement = nodes.OfType<OperationExecutionNode>().SelectMany(node => node.GetRequirementsArray())
                .Single(r => r.Map.ToString() == map);
            return (requirement.Map.ToString(), requirement.InternalAlias, requirement.ReadBindings!.ToString(false));
        }
    }

    [Theory]
    [InlineData("id", true)]
    [InlineData("name(short: false)", false)]
    public void Plan_Should_PreserveRequirementPolicyMatching_When_ConsumerIsProtected(string siblings, bool exclusive)
    {
        // arrange
        var schema = ExtendedRequirementAliasTests.ComposeProtectedProfileSchema(
            "name(short: true) ?? name(short: false)");
        var plan = PlanOperation(schema, $"{{ profile {{ {siblings} display }} }}");

        // act
        var parsed = RoundTrip(schema, plan);
        var fresh = Inspect(plan);
        var reloaded = Inspect(parsed);

        // assert
        Assert.Equal(exclusive ? ["fusion__requirement_name_0", "name"] : [], fresh);
        Assert.Equal(fresh, reloaded);

        static string[] Inspect(OperationPlan value)
        {
            var producer = value.RootNodes.OfType<OperationExecutionNode>().Single();
            var consumer = value.AllNodes.OfType<OperationExecutionNode>().Single(node => node != producer);
            var gate = consumer.Conditions.ToArray().Single().VariableName;
            var document = Utf8GraphQLParser.Parse(producer.Operation.Value.Span);
            return document.Definitions.OfType<OperationDefinitionNode>().Single().SelectionSet.Selections.OfType<FieldNode>()
                .Single().SelectionSet!.Selections.OfType<FieldNode>()
                .Where(field => field.Name.Value == "name" && field.Directives.Any(directive => directive.Name.Value == "skip"
                    && directive.Arguments.Single().Value is VariableNode variable && variable.Name.Value == gate))
                .Select(field => field.Alias?.Value ?? field.Name.Value).Order(StringComparer.Ordinal).ToArray();
        }
    }

    [Theory]
    [InlineData("details.name(short: true)", "String", "details { name(short: false) }", "\"true-value\"")]
    [InlineData("details.name(short: false)", "String", "details { name(short: true) }", "\"true-value\"")]
    [InlineData("details.name(short: true)", "String", "id", "\"false-value\"")]
    [InlineData("name(short: true)", "String", "name(short: false)", "\"true-value\"")]
    [InlineData("details.{ name(short: true) }", "NameInput", "details { name(short: false) }", "{\"name\":\"true-value\"}")]
    [InlineData("{ label: details.name(short: true) alternate: details.name(short: false) }", "NamesInput", "details { name(short: false) }", "{\"label\":\"true-value\",\"alternate\":\"false-value\"}")]
    [InlineData("history[{ label: name(short: true) }]", "[LabelInput]", "history { name(short: false) }", "[{\"label\":\"true-value\"},null]")]
    public void Plan_Should_ProjectBoundValue_When_NativeRequirementIsStructural(
        string map, string type, string sibling, string expected)
    {
        // arrange
        var schema = CreateNativeSchema(map, type);
        var plan = PlanOperation(schema, $"{{ profile {{ {sibling} display }} }}");

        // act
        var fresh = ProjectNative(schema, plan, map);
        var parsed = ProjectNative(schema, RoundTrip(schema, plan), map);

        // assert
        fresh.MatchInlineSnapshot(expected);
        Assert.Equal(fresh, parsed);
    }

    [Fact]
    public void Plan_Should_ProjectBoundValue_When_ConcreteTypeNarrowsNestedRead()
    {
        // arrange
        const string map = "subject<Details>.name(short: true)";
        var schema = CreateNativeSchema(map, "String");
        var plan = PlanOperation(schema,
            "{ profile { subject { ... on Details { name(short: false) } ... on Guest { name(short: true) } } display } }");

        // act
        var fresh = ProjectNative(schema, plan, map);
        var parsed = ProjectNative(schema, RoundTrip(schema, plan), map);

        // assert
        Assert.Equal(("\"true-value\"", "\"true-value\""), (fresh, parsed));
    }

    [Fact]
    public void Plan_Should_UseLegacyAlias_When_BindingIsNotAvailable()
    {
        // arrange
        const string map = "name(short: true)";
        var schema = CreateNativeSchema(map, "String");
        var plan = PlanOperation(schema, "{ profile { name(short: false) display } }");

        // act
        var fast = ProjectNative(schema, plan, map, legacy: true);
        var general = ProjectNative(schema, RoundTrip(schema, plan), map, legacy: true, forwardVariable: true);

        // assert
        Assert.Equal(("\"true-value\"", "\"true-value\""), (fast, general));
    }

    [Fact]
    public void Plan_Should_NotReadConflictingClientValue_When_BoundResponseIsMissing()
    {
        // arrange
        const string map = "details.name(short: true)";
        var schema = CreateNativeSchema(map, "String");
        var plan = PlanOperation(schema, "{ profile { details { name(short: false) } display } }");

        // act
        var fresh = ProjectNative(schema, plan, map, missingBoundResponse: true);
        var parsed = ProjectNative(schema, RoundTrip(schema, plan), map, missingBoundResponse: true);

        // assert
        Assert.Equal((null, null), (fresh, parsed));
    }

    private static FusionSchemaDefinition CreateNativeSchema(string map, string type)
        => ComposeSchema(
            """
            # name: a
            type Query { profile: Profile }
            type Profile {
                id: ID! @shareable
                name(short: Boolean!): String
                details: Details
                history: [Details]
                subject: Subject
            }
            interface Subject { name(short: Boolean!): String }
            type Details implements Subject { name(short: Boolean!): String @shareable }
            type Guest implements Subject { name(short: Boolean!): String }
            """,
            $$"""
            # name: b
            type Query { profileById(id: ID!): Profile @lookup @internal }
            type Profile {
                id: ID! @shareable
                display(value: {{type}} @require(field: {{new StringValueNode(map)}})): String
            }
            type Details { name(short: Boolean!): String @shareable }
            input LabelInput { label: String }
            input NameInput { name: String }
            input NamesInput { label: String alternate: String }
            """);

    private static string? ProjectNative(
        FusionSchemaDefinition schema,
        OperationPlan plan,
        string map,
        bool missingBoundResponse = false,
        bool legacy = false,
        bool forwardVariable = false)
    {
        var producer = plan.RootNodes.OfType<OperationExecutionNode>().Single();
        var consumer = plan.AllNodes.OfType<OperationExecutionNode>().Single(node => node != producer);
        var requirements = consumer.GetRequirementsArray();
        var canonicalMap = FieldSelectionMapParser.Parse(map).ToString();
        var requirement = requirements.Single(r => r.Map.ToString() == canonicalMap);
        if (legacy)
        {
            requirements = requirements.Replace(requirement, requirement with { ReadBindings = null });
        }
        using var resultArena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(resultArena, schema, DefaultErrorHandler.Default, plan.Operation,
            ErrorHandlingMode.Propagate, includeFlags: default, deferFlags: default, pathSegmentLocalPoolCapacity: 16);
        var payload = missingBoundResponse
            ? """{"data":{"profile":{"id":"p1","details":{"name":"false-value"}}}}"""u8.ToArray()
            : """
              {"data":{"profile":{"id":"p1","name":"false-value","fusion__requirement_name_0":"true-value",
                "details":{"name":"false-value","fusion__requirement_name_0":"true-value"},
                "subject":{"__typename":"Details","name":"false-value","fusion__requirement_name_0":"true-value"},
                "history":[{"name":"false-value","fusion__requirement_name_0":"true-value"},null]}}}
              """u8.ToArray();
        var result = SourceResultDocument.Parse(sourceArena, payload, payload.Length);
        Assert.True(store.AddPartialResults(SelectionPath.Root, [new SourceSchemaResult(CompactPath.Root, result)],
            producer.ResultSelectionSet, containsErrors: false));
        ObjectFieldNode[] forwarded = forwardVariable ? [new("forwarded", new BooleanValueNode(true))] : [];
        var variables = store.CreateVariableValueSets(consumer.Target, forwarded, requirements.AsSpan());
        if (variables.IsEmpty)
        {
            return null;
        }

        using var json = JsonDocument.Parse(variables.Single().Values.AsSequence());
        return JsonSerializer.Serialize(json.RootElement.GetProperty(requirement.Key));
    }

    private static OperationPlan RoundTrip(FusionSchemaDefinition schema, OperationPlan plan)
    {
        var compiler = new OperationCompiler(schema, new DefaultObjectPoolProvider().CreateFieldMapPool());
        var parser = new JsonOperationPlanParser(compiler, TestPolicyResolver.Create());
        return parser.Parse(Encoding.UTF8.GetBytes(new JsonOperationPlanFormatter().Format(plan)));
    }
}
