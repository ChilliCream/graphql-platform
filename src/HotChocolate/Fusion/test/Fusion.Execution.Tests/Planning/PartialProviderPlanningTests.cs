using System.Text;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Types;
using Microsoft.Extensions.ObjectPool;

namespace HotChocolate.Fusion.Planning;

public sealed class PartialProviderPlanningTests : FusionTestBase
{
    // c lists the items, k serves the sku of an item and b the owner of a photo.
    private const string CatalogSchema =
        """
        # name: c
        type Query { items: [Item!]! hits: [Hit!]! itemById(id: ID!): Item @lookup @internal }
        union Hit = Item | Bundle
        type Bundle @key(fields: "id") { id: ID! }
        type Item @key(fields: "id") { id: ID! media(kind: String): Media medias: [Media] grid: [[Media]] cover: Cover }
        union Media = Photo | Video
        type Photo @key(fields: "id") { id: ID! }
        type Video { owner: Owner }
        type Cover @key(fields: "id") { id: ID! }
        type Owner { name: String @shareable }
        """;

    private const string KeySchema =
        """
        # name: k
        type Query { itemById(id: ID!): Item @lookup @internal }
        type Item @key(fields: "id") @key(fields: "sku") { id: ID! sku: String! }
        """;

    private const string PhotoSchema =
        """
        # name: b
        type Query {
          photoById(id: ID!): Photo @lookup @internal
          coverById(id: ID!): Cover @lookup @internal
          itemById(id: ID!): Item @lookup @internal
          bundleById(id: ID!): Bundle @lookup @internal
        }
        type Bundle @key(fields: "id") { id: ID! media: Photo }
        type Item @key(fields: "id") @key(fields: "price") { id: ID! price: Int! }
        type Photo @key(fields: "id") { id: ID! owner: Owner title: String }
        type Cover @key(fields: "id") { id: ID! name: String owner: Owner }
        type Owner { name: String @shareable }
        """;

    private const string LabelTypes =
        """
        union Media = Photo | Video
        type Photo { owner: Owner @external title: String @external }
        type Video { owner: Owner @external }
        type Owner { name: String @external }
        input PhotoInput { name: String title: String }
        """;

    [Fact]
    public void Plan_Should_MakeOnlyPartialProviderOptional_When_AnotherNodeDeliversKey()
    {
        // arrange
        var schema = ComposeLabels(
            """
            ownerLabel(name: String @require(field: "media<Photo>.owner.name | media<Video>.owner.name")): String
            """);

        // act
        var (planned, parsed) = PlanAndParse(schema, "{ items { ownerLabel } }");

        // assert
        Assert.Equal(planned, parsed);
        planned.MatchInlineSnapshot(
            """
            c 1 required=[] optional=[]
            r 2 required=[1, 4] optional=[3]
            b 3 required=[1] optional=[]
            k 4 required=[1] optional=[]

            """);
    }

    [Fact]
    public void Plan_Should_MakeOnlyPartialProviderOptional_When_RequiringSchemaRunsBatch()
    {
        // arrange
        var schema = ComposeLabels(
            """
            ownerLabel(name: String @require(field: "media<Photo>.owner.name | media<Video>.owner.name")): String
            skuLabel(sku: String @require(field: "cover.name")): String
            """);

        // act
        var (planned, parsed) = PlanAndParse(schema, "{ items { ownerLabel skuLabel } }");

        // assert
        Assert.Equal(planned, parsed);
        planned.MatchInlineSnapshot(
            """
            c 1 required=[] optional=[]
            b 8 required=[] optional=[1]
              operation 3 required=[1] optional=[]
              operation 5 required=[1] optional=[]
            r 9 required=[] optional=[1, 8, 10]
              operation 2 required=[1, 3, 6] optional=[]
              operation 4 required=[1, 6] optional=[5]
            k 10 required=[] optional=[1]
              operation 6 required=[1] optional=[]

            """);
    }

    [Theory]
    [InlineData("name: String @require(field: \"media(kind: \\\"x\\\")<Photo>.owner.name\")")]
    [InlineData("names: [String] @require(field: \"medias[<Photo>.owner.name | <Video>.owner.name]\")")]
    [InlineData("names: [[String]] @require(field: \"grid[[<Photo>.owner.name | <Video>.owner.name]]\")")]
    [InlineData("photo: PhotoInput @require(field: \"{ name: media<Photo>.owner.name, title: media<Photo>.title }\")")]
    [InlineData("photo: PhotoInput @require(field: \"media<Photo>.owner.{ name }\")")]
    public void Plan_Should_MakePhotoProviderOptional_When_RequirementReadsItBelowTypeCondition(string argument)
    {
        // arrange
        var schema = ComposeLabels($"ownerLabel({argument}): String");

        // act
        var plan = PlanOperation(schema, "{ items { ownerLabel media { __typename } } }");

        // assert
        Assert.Equal("required=[c, k] optional=[b]", DescribeRequiringNode(plan));
    }

    [Theory]
    [InlineData("items { ownerLabel cover { name } }")]
    [InlineData("items { ownerLabel cover { owner { name } } }")]
    [InlineData("items { ownerLabel price }")]
    [InlineData("hits { ... on Item { ownerLabel } ... on Bundle { media { title } } }")]
    public void Plan_Should_MakePhotoProviderOptional_When_ItsBatchAlsoServesClientSelection(string selection)
    {
        // arrange
        var schema = ComposeLabels(
            """
            ownerLabel(name: String @require(field: "media<Photo>.owner.name | media<Video>.owner.name")): String
            """);

        // act
        var plan = PlanOperation(schema, $"{{ {selection} }}");

        // assert
        Assert.Equal("required=[c, k] optional=[b]", DescribeRequiringNode(plan));
    }

    [Theory]
    [InlineData("name: String @require(field: \"cover.name\")")]
    [InlineData("name: String @require(field: \"media<Photo>.owner.name ?? media<Video>.owner.name\")")]
    [InlineData(
        "name: String @require(field: \"media<Photo>.owner.name\") cover: String @require(field: \"cover.name\")")]
    [InlineData(
        "name: String @require(field: \"media<Photo>.owner.name\") "
        + "cover: String @require(field: \"cover.name ?? cover.name\")")]
    public void Plan_Should_KeepProviderRequired_When_RequirementIsNotOnlyReadBelowTypeCondition(string arguments)
    {
        // arrange
        var schema = ComposeLabels($"ownerLabel({arguments}): String");

        // act
        var plan = PlanOperation(schema, "{ items { ownerLabel } }");

        // assert
        Assert.Equal("required=[b, c, k] optional=[]", DescribeRequiringNode(plan));
    }

    [Fact]
    public void Plan_Should_KeepProviderRequired_When_ItsBatchAlsoServesKey()
    {
        // arrange
        var schema = ComposeSchema(
            CatalogSchema,
            PhotoSchema,
            $$"""
            # name: r
            type Query { itemByPrice(price: Int!): Item @lookup @internal }
            type Item @key(fields: "price") {
              price: Int!
              media(kind: String): Media @external
              ownerLabel(name: String @require(field: "media<Photo>.owner.name | media<Video>.owner.name")): String
            }
            {{LabelTypes}}
            """);

        // act
        var plan = PlanOperation(schema, "{ items { ownerLabel } }");

        // assert
        Assert.Equal("required=[b, c] optional=[]", DescribeRequiringNode(plan));
    }

    [Fact]
    public void Plan_Should_KeepProviderRequired_When_RequirementReadsContext()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: c
            type Query { users: [User!]! itemById(id: ID!): Item @lookup @internal }
            type User @key(fields: "id") { id: ID! items: [Item!]! @shareable }
            type Item @key(fields: "id") { id: ID! media: Media }
            union Media = Photo | Video
            type Photo @key(fields: "id") { id: ID! }
            type Video { owner: Owner }
            type Owner { name: String @shareable }
            """,
            """
            # name: b
            type Query { photoById(id: ID!): Photo @lookup @internal userById(id: ID!): User @lookup @internal }
            type Photo @key(fields: "id") { id: ID! owner: Owner }
            type User @key(fields: "id") { id: ID! locale: String }
            type Owner { name: String @shareable }
            """,
            $$"""
            # name: r
            type Query { me: User itemById(id: ID!): Item @lookup @internal }
            type User @key(fields: "id") @context(name: "user") { id: ID! items: [Item!]! @shareable }
            type Item @key(fields: "id") {
              id: ID!
              media: Media @external
              ownerLabel(
                locale: String @require(field: "$user.locale")
                name: String @require(field: "media<Photo>.owner.name | media<Video>.owner.name")
              ): String
            }
            {{LabelTypes}}
            """);

        // act
        var plan = PlanOperation(schema, "{ users { items { ownerLabel } } }");

        // assert
        Assert.Equal("required=[b, c] optional=[]", DescribeRequiringNode(plan));
    }

    private static FusionSchemaDefinition ComposeLabels(string fields)
        => ComposeSchema(
            CatalogSchema,
            KeySchema,
            PhotoSchema,
            $$"""
            # name: r
            type Query { itemBySku(sku: String!): Item @lookup @internal }
            type Item @key(fields: "sku") {
              sku: String!
              media(kind: String): Media @external
              medias: [Media] @external
              grid: [[Media]] @external
              {{fields}}
            }
            {{LabelTypes}}
            """);

    private static (string Planned, string Parsed) PlanAndParse(FusionSchemaDefinition schema, string operation)
    {
        var plan = PlanOperation(schema, operation);
        var json = new JsonOperationPlanFormatter().Format(plan);
        var compiler = new OperationCompiler(schema, new DefaultObjectPoolProvider().CreateFieldMapPool());
        var parser = new JsonOperationPlanParser(compiler, TestPolicyResolver.Create());

        return (DescribeDependencies(plan), DescribeDependencies(parser.Parse(Encoding.UTF8.GetBytes(json))));
    }

    private static string DescribeRequiringNode(OperationPlan plan)
    {
        var node = Assert.Single(plan.AllNodes, n => n.SchemaName == "r");

        return $"required=[{Join(node.Dependencies)}] optional=[{Join(node.OptionalDependencies)}]";

        static string Join(ReadOnlySpan<IOperationPlanNode> nodes)
            => string.Join(", ", nodes.ToArray().OfType<ExecutionNode>().Select(node => node.SchemaName).Order());
    }

    private static string DescribeDependencies(OperationPlan plan)
    {
        var builder = new StringBuilder();

        foreach (var node in plan.AllNodes)
        {
            Append(node, node.SchemaName);

            if (node is OperationBatchExecutionNode batch)
            {
                foreach (var operation in batch.Operations)
                {
                    Append(operation, "  operation");
                }
            }
        }

        return builder.ToString();

        void Append(IOperationPlanNode node, string? label)
            => builder.AppendLine(
                $"{label} {node.Id} required=[{Join(node.Dependencies)}] optional=[{Join(node.OptionalDependencies)}]");

        static string Join(ReadOnlySpan<IOperationPlanNode> nodes)
            => string.Join(", ", nodes.ToArray().Select(node => node.Id));
    }
}
