using System.Text;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using Microsoft.Extensions.ObjectPool;

namespace HotChocolate.Fusion.Planning;

public sealed class DeferredContextRequirementCollisionTests(ITestOutputHelper output) : FusionTestBase
{
    private const string Map = """
        $userContext.billing.currency(region: "US").isoCode ?? $userContext.billing.currency(region: "CA").isoCode
        """;

    [Theory]
    [InlineData("EU", 3)]
    [InlineData("US", 2)]
    [InlineData(null, 2)]
    public void Plan_Should_KeepDistinctCurrencyKeys_When_DeferredRequirementImportsParentContext(
        string? clientRegion,
        int expectedKeyCount)
    {
        // arrange
        var schema = CreateSchema();
        var plan = PlanOperation(schema, CreateQuery(clientRegion, "... @defer { amount }"));

        // act
        var parsed = RoundTrip(schema, plan);
        var freshProducer = GetProducer(plan);
        var variants = GetCurrencies(GetSource(freshProducer));
        var actual = new List<string>();
        var importsMatchConsumers = new List<bool>();
        foreach (var value in new[] { plan, parsed })
        {
            var producer = GetProducer(value);
            var incremental = value.IncrementalPlans.Single();
            var imported = incremental.Requirements.Single(r => !r.ContextRoots.IsDefaultOrEmpty);
            var consumer = incremental.AllNodes.OfType<OperationExecutionNode>()
                .Single(node => node.GetRequirementsArray().Any(r => !r.ContextRoots.IsDefaultOrEmpty));
            var consumed = consumer.GetRequirementsArray().Single(r => !r.ContextRoots.IsDefaultOrEmpty);

            output.WriteLine($"{(ReferenceEquals(value, plan) ? "Fresh" : "Parsed")} producer: {GetSource(producer)}");
            output.WriteLine($"Compiled parent: {value.Operation.Definition}");
            output.WriteLine($"Import: {imported.Map}; bindings: {DescribeBindings(imported)}");
            output.WriteLine($"Consumer: {consumed.Map}; bindings: {DescribeBindings(consumed)}");

            actual.Add(FormatFields(GetCurrencies(GetSource(producer))));
            actual.Add(FormatCompiledFields(value.Operation.Definition));
            actual.Add(FormatFields(GetCurrencies(value.Operation.Definition, publicOnly: true)));
            actual.Add(DescribeBindings(imported));
            actual.Add(DescribeBindings(consumed));
            actual.Add(imported.Map.ToString());
            actual.Add(consumed.Map.ToString());
            importsMatchConsumers.Add(imported.Key == consumed.Key
                && imported.InternalAlias is null
                && consumed.InternalAlias is null
                && consumer.ParentDependencies.SequenceEqual([producer.Id]));
        }

        // assert
        Assert.Equal(expectedKeyCount, variants.Select(ResponseName).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(expectedKeyCount, variants.Length);
        Assert.Equal(clientRegion is null ? null : "currency",
            clientRegion is null ? null : ResponseName(variants.Single(field => Region(field) == clientRegion)));
        Assert.Equal([true, true], importsMatchConsumers);
        var us = variants.Single(field => Region(field) == "US");
        var ca = variants.Single(field => Region(field) == "CA");
        var fields = FormatFields(variants);
        var client = clientRegion is null ? "{ }" : FormatFields(variants.Where(field => Region(field) == clientRegion));
        var bindings = $"userContext at $.me []: {{ billing {{ {ca.ToString(false)} {us.ToString(false)} }} }}";
        var map = $"{ContextPath(us)} ?? {ContextPath(ca)}";
        actual.MatchInlineSnapshots(
        [
            fields, fields, client, bindings, bindings, map, map,
            fields, fields, client, bindings, bindings, map, map
        ]);
    }

    [Fact]
    public void Plan_Should_KeepDistinctCurrencyKeys_When_ContextConsumerIsNotDeferred()
    {
        // arrange
        var schema = CreateSchema();
        var plan = PlanOperation(schema, CreateQuery("EU", "amount"));

        // act
        var parsed = RoundTrip(schema, plan);
        var variants = GetCurrencies(GetSource(GetProducer(plan)));

        // assert
        Assert.Equal(3, variants.Select(ResponseName).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("currency", ResponseName(variants.Single(field => Region(field) == "EU")));
        var fields = FormatFields(variants);
        new[]
        {
            FormatFields(GetCurrencies(GetSource(GetProducer(parsed)))),
            FormatCompiledFields(plan.Operation.Definition),
            FormatCompiledFields(parsed.Operation.Definition)
        }.MatchInlineSnapshots([fields, fields, fields]);
    }

    private static FusionSchemaDefinition CreateSchema()
        => ComposeSchema($$"""
            type Query { me: User transactionById(id: ID!): Transaction @lookup @internal }
            type User @context(name: "userContext") { billing: Preferences! latestTransaction: Transaction! }
            type Preferences { currency(region: String): Currency! }
            type Currency { isoCode: String }
            type Transaction @key(fields: "id") {
                id: ID!
                amount(currency: String @require(field: {{new StringValueNode(Map)}})): Int!
            }
            """);

    private static string CreateQuery(string? clientRegion, string amountSelection)
    {
        var billing = clientRegion is null ? "" : $$"""billing { currency(region: "{{clientRegion}}") { isoCode } }""";
        return $$"""{ me { {{billing}} latestTransaction { id {{amountSelection}} } } }""";
    }

    private static OperationPlan RoundTrip(FusionSchemaDefinition schema, OperationPlan plan)
    {
        var compiler = new OperationCompiler(schema, new DefaultObjectPoolProvider().CreateFieldMapPool());
        var parser = new JsonOperationPlanParser(compiler, TestPolicyResolver.Create());
        return parser.Parse(Encoding.UTF8.GetBytes(new JsonOperationPlanFormatter().Format(plan)));
    }

    private static OperationExecutionNode GetProducer(OperationPlan plan)
        => plan.RootNodes.OfType<OperationExecutionNode>().Single();

    private static OperationDefinitionNode GetSource(OperationExecutionNode producer)
        => Utf8GraphQLParser.Parse(producer.Operation.Value.Span).Definitions.OfType<OperationDefinitionNode>().Single();

    private static FieldNode[] GetCurrencies(OperationDefinitionNode operation, bool publicOnly = false)
        => operation.SelectionSet.Selections.OfType<FieldNode>()
            .Where(field => ResponseName(field) == "me")
            .SelectMany(field => field.SelectionSet!.Selections.OfType<FieldNode>())
            .Where(field => ResponseName(field) == "billing" && (!publicOnly || IsPublic(field)))
            .SelectMany(field => field.SelectionSet!.Selections.OfType<FieldNode>())
            .Where(field => field.Name.Value == "currency" && (!publicOnly || IsPublic(field)))
            .ToArray();

    private static bool IsPublic(FieldNode field)
        => !field.Directives.Any(directive => directive.Name.Value == "fusion__requirement");

    private static string FormatCompiledFields(OperationDefinitionNode operation)
        => FormatFields(GetCurrencies(operation)
            .Select(field => field.WithDirectives([]).WithSelectionSet(new SelectionSetNode(
                field.SelectionSet!.Selections.Cast<FieldNode>().Select(child => child.WithDirectives([])).ToArray())))
            .DistinctBy(field => field.ToString(false)));

    private static string FormatFields(IEnumerable<FieldNode> fields)
    {
        var ordered = fields.OrderBy(Region, StringComparer.Ordinal).ToArray();
        return ordered.Length == 0 ? "{ }" : new SelectionSetNode(ordered).ToString(false);
    }

    private static string DescribeBindings(OperationRequirement requirement)
    {
        var root = requirement.ContextRoots.Single();
        var binding = requirement.ContextReadBindings.Single();
        var text = binding is null ? "<absent>"
            : ReferenceEquals(binding, OperationRequirement.UnresolvedReadBindings) ? "<unresolved>"
            : $"{{ billing {FormatFields(binding.Selections.OfType<FieldNode>().Single(field =>
                field.Name.Value == "billing" && ResponseName(field) == "billing" && field.Arguments.Count == 0)
                .SelectionSet!.Selections.Cast<FieldNode>())} }}";
        return $"{root.Name} at {root.Path} [{string.Join(", ", root.TypeNames)}]: {text}";
    }

    private static string ContextPath(FieldNode field)
        => field.Alias is { } alias
            ? $"$userContext.billing.{alias.Value}.isoCode"
            : $"$userContext.billing.currency(region: {new StringValueNode(Region(field))}).isoCode";

    private static string ResponseName(FieldNode field) => field.Alias?.Value ?? field.Name.Value;

    private static string Region(FieldNode field)
        => ((StringValueNode)field.Arguments.Single(argument => argument.Name.Value == "region").Value).Value;
}
