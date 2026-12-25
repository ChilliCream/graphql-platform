#pragma warning disable RCS1102 // Make class static
using System.Reflection;
using System.Text.Json;
using HotChocolate.Execution;
using HotChocolate.Execution.Processing;
using HotChocolate.Language;
using HotChocolate.Tests;
using HotChocolate.Types.Descriptors;
using HotChocolate.Types.Relay;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Types;

public sealed class NodeResolverTests
{
    [Fact]
    public async Task NodeResolver_ResolveNode()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddGlobalObjectIdentification()
                .AddType<EntityType>()
                .AddQueryType<Query>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ node(id: \"RW50aXR5OmZvbw==\")  "
            + "{ ... on Entity { id name } } }",
            TestContext.Current.CancellationToken);

        // assert
        result.ToJson().MatchSnapshot();
    }

    [Fact]
    public async Task NodeResolver_ResolveNode_DynamicField()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddGlobalObjectIdentification()
                .AddObjectType<Entity>(d =>
                {
                    d.ImplementsNode()
                        .ResolveNode<string>(
                            (_, id) => Task.FromResult<Entity?>(new Entity { Name = id }))
                        .Resolve(ctx => ctx.Parent<Entity>().Id);
                })
                .AddQueryType<Query>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ node(id: \"RW50aXR5OmZvbw==\")  "
            + "{ ... on Entity { id name } } }",
            TestContext.Current.CancellationToken);

        // assert
        result.ToJson().MatchSnapshot();
    }

    [Fact]
    public async Task NodeResolver_ResolveNode_DynamicFieldObject()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddGlobalObjectIdentification()
                .AddObjectType<Entity>(d =>
                {
                    d.ImplementsNode()
                        .ResolveNode<string>((_, id) =>
                            Task.FromResult<Entity?>(new Entity { Name = id }))
                        .Resolve(ctx => ctx.Parent<Entity>().Id);
                })
                .AddQueryType<Query>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ node(id: \"RW50aXR5OmZvbw==\")  "
            + "{ ... on Entity { id name } } }",
            TestContext.Current.CancellationToken);

        // assert
        result.ToJson().MatchSnapshot();
    }

    [Fact]
    public async Task NodeResolverObject_ResolveNode_DynamicField()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddGlobalObjectIdentification()
                .AddObjectType(d =>
                {
                    d.Name("Entity");
                    d.ImplementsNode()
                        .ResolveNode<string>(
                            (_, id) => Task.FromResult<object?>(new Entity { Name = id }))
                        .Resolve(ctx => ctx.Parent<Entity>().Id);
                    d.Field("name")
                        .Type<StringType>()
                        .Resolve(t => t.Parent<Entity>().Name);
                })
                .AddQueryType(d =>
                {
                    d.Name("Query")
                        .Field("entity")
                        .Type(new NamedTypeNode("Entity"))
                        .Resolve(new Entity { Name = "foo" });
                })
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ node(id: \"RW50aXR5OmZvbw==\")  "
            + "{ ... on Entity { id name } } }",
            TestContext.Current.CancellationToken);

        // assert
        result.ToJson().MatchSnapshot();
    }

    [Fact]
    public async Task NodeResolverObject_ResolveNode_DynamicFieldObject()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddGlobalObjectIdentification()
                .AddObjectType(d =>
                {
                    d.Name("Entity");
                    d.ImplementsNode()
                        .ResolveNode<string>(
                            (_, id) => Task.FromResult<object?>(new Entity { Name = id }))
                        .Resolve(ctx => ctx.Parent<Entity>().Id);
                    d.Field("name")
                        .Type<StringType>()
                        .Resolve(t => t.Parent<Entity>().Name);
                })
                .AddQueryType(d =>
                {
                    d.Name("Query")
                        .Field("entity")
                        .Type(new NamedTypeNode("Entity"))
                        .Resolve(new Entity { Name = "foo" });
                })
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ node(id: \"RW50aXR5OmZvbw==\")  "
            + "{ ... on Entity { id name } } }",
            TestContext.Current.CancellationToken);

        // assert
        result.ToJson().MatchSnapshot();
    }

    [Fact]
    public async Task NodeResolver_ResolveNode_WithInterface()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddGlobalObjectIdentification()
            .AddQueryType<Query>()
            .AddType<Entity3>()
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(
            """
            {
                node(id: "RW50aXR5Mzox") {
                    ... on Entity3 {
                        id
                    }
                }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        result.ToJson().MatchSnapshot();
    }

    [Fact]
    public async Task NodeAttribute_On_Extension()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<Query>()
            .AddTypeExtension<EntityExtension>()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task NodeAttribute_On_Extension2()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<Query>()
            .AddTypeExtension<EntityExtension2>()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task NodeAttribute_On_Extension3()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<Query>()
            .AddTypeExtension<EntityExtension3>()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task NodeAttribute_On_Extension4()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<Query>()
            .AddTypeExtension<EntityExtension4>()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task NodeAttribute_On_Extension_Fetch_Through_Node_Field()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<Query>()
            .AddTypeExtension<EntityExtension>()
            .AddGlobalObjectIdentification()
            .ExecuteRequestAsync(
                """
                {
                    node(id: "RW50aXR5OmFiYw==") {
                        ... on Entity {
                            name
                        }
                    }
                }
                """,
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task NodeAttribute_On_Extension_Fetch_Through_Node_Field_With_NonId_Argument_Name()
    {
        var result = await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<Query>()
            .AddTypeExtension<EntityExtensionWithNonIdArgument>()
            .AddGlobalObjectIdentification()
            .ExecuteRequestAsync(
                """
                {
                    node(id: "RW50aXR5OmFiYw==") {
                        ... on Entity {
                            name
                        }
                    }
                }
                """,
                cancellationToken: TestContext.Current.CancellationToken);

        var operationResult = result.ExpectOperationResult();

        Assert.True(
            operationResult.Errors.Count == 0,
            $"Expected no errors but got: {operationResult.ToJson()}");

        using var document = JsonDocument.Parse(operationResult.ToJson());
        var node = document.RootElement.GetProperty("data").GetProperty("node");

        Assert.Equal(JsonValueKind.Object, node.ValueKind);
        Assert.Equal(JsonValueKind.String, node.GetProperty("name").ValueKind);
    }

    // Ensure Issue 7829 is fixed.
    [Fact]
    public async Task NodeAttribute_On_Extension_With_Renamed_Id()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<QueryEntityRenamed>()
            .AddTypeExtension<EntityExtensionRenamingId>()
            .ExecuteRequestAsync(
                """
                {
                  entity(id: 5) {
                    id
                    data
                  }
                }
                """,
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task NodeResolver_And_AsSelector()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .ModifyCostOptions(o => o.DefaultListSize = 1)
                .AddGlobalObjectIdentification()
                .AddTypeExtension<EntityExtension5>()
                .AddTypeExtension<Entity2Extension1>()
                .AddQueryType<Query>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            """
            {
                nodes(ids: ["RW50aXR5OmZvbw=="]) {
                    id
                }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Empty(result.ExpectOperationResult().Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Nodes_Should_ReportErrorOfElement_When_NodeResolverReturnsError(
        bool completeAsynchronously)
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddGlobalObjectIdentification()
                .AddObjectType(d =>
                {
                    d.Name("Entity");
                    d.ImplementsNode()
                        .ResolveNode<string>(async (_, id) =>
                        {
                            if (id == "foo")
                            {
                                return new Entity { Name = id };
                            }

                            if (completeAsynchronously)
                            {
                                await Task.Yield();
                            }

                            return ErrorBuilder.New()
                                .SetMessage("The entity is locked.")
                                .SetCode("ENTITY_LOCKED")
                                .Build();
                        })
                        .Resolve(ctx => ctx.Parent<Entity>().Id);
                    d.Field("name")
                        .Type<StringType>()
                        .Resolve(t => t.Parent<Entity>().Name);
                })
                .AddQueryType(d =>
                {
                    d.Name("Query")
                        .Field("entity")
                        .Type(new NamedTypeNode("Entity"))
                        .Resolve(new Entity { Name = "foo" });
                })
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            """
            {
                nodes(ids: ["RW50aXR5OmZvbw==", "RW50aXR5OmJhcg=="]) {
                    ... on Entity {
                        name
                    }
                }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The entity is locked.",
                  "path": [
                    "nodes",
                    1
                  ],
                  "extensions": {
                    "code": "ENTITY_LOCKED"
                  }
                }
              ],
              "data": {
                "nodes": [
                  {
                    "name": "foo"
                  },
                  null
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task NodeResolver_QueryField_Without_Node_And_Nodes_Fields()
    {
        // arrange
        var builder = new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<QueryWithoutNodeAndNodesFields>()
            .AddGlobalObjectIdentification(o =>
            {
                o.AddNodeField = false;
                o.AddNodesField = false;
            });

        // act
        var schema = await builder.BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        schema.ToString().MatchSnapshot();
    }

    [Fact]
    public async Task NodeResolver_ResolveNode_Without_Node_And_Nodes_Fields()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<QueryWithoutNodeAndNodesFields>()
                .AddGlobalObjectIdentification(o =>
                {
                    o.AddNodeField = false;
                    o.AddNodesField = false;
                })
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ entity(id: \"RW50aXR5OmZvbw==\") { id name } }",
            TestContext.Current.CancellationToken);

        // assert
        result.ToJson().MatchSnapshot();
    }

    [Fact]
    public async Task NodeResolver_InvalidId_Without_Node_And_Nodes_Fields()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<QueryWithoutNodeAndNodesFields>()
                .AddGlobalObjectIdentification(o =>
                {
                    o.AddNodeField = false;
                    o.AddNodesField = false;
                })
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ entity(id: \"invalid\") { id name } }",
            TestContext.Current.CancellationToken);

        // assert
        result.ToJson().MatchSnapshot();
    }

    [Fact]
    public void NodeAttribute_Type_Builds_Without_Node_And_Nodes_Fields()
    {
        // arrange
        var builder = SchemaBuilder.New()
            .AddGlobalObjectIdentification(o =>
            {
                o.AddNodeField = false;
                o.AddNodesField = false;
            })
            .AddQueryType<Query>()
            .AddType<Entity3>();

        // act
        var schema = builder.Create();

        // assert
        schema.ToString().MatchSnapshot();
    }

    [Fact]
    public async Task ImplementsNode_ResolveNode_Type_Builds_Without_Node_And_Nodes_Fields()
    {
        // arrange
        var builder = new ServiceCollection()
            .AddGraphQLServer()
            .AddGlobalObjectIdentification(o =>
            {
                o.AddNodeField = false;
                o.AddNodesField = false;
            })
            .AddObjectType<Entity>(d =>
            {
                d.ImplementsNode()
                    .ResolveNode<string>(
                        (_, id) => Task.FromResult<Entity?>(new Entity { Name = id }))
                    .Resolve(ctx => ctx.Parent<Entity>().Id);
            })
            .AddQueryType<Query>();

        // act
        var schema = await builder.BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        schema.ToString().MatchSnapshot();
    }

    [Fact]
    public async Task ResolveNodeWith_Should_ApplyResolverDirectives_When_NodeDescriptorIsTyped()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQLServer()
            .AddGlobalObjectIdentification()
            .AddDirectiveType<UpperCaseDirectiveType>()
            .AddObjectType<Entity>(d =>
            {
                d.ImplementsNode()
                    .IdField(t => t.Id)
                    .ResolveNodeWith<EntityResolvers>(_ => EntityResolvers.GetEntity(null!));
            })
            .AddQueryType<Query>()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ node(id: \"RW50aXR5OmZvbw==\") { ... on Entity { name } } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "node": {
                  "name": "FOO"
                }
              }
            }
            """);
    }

    public class Query
    {
        public Entity GetEntity(string name) => new Entity { Name = name };

        public Entity2 GetEntity2(string name) => new Entity2 { Name = name };
    }

    public class QueryWithoutNodeAndNodesFields
    {
        [NodeResolver]
        public Entity GetEntity(string id) => new() { Name = id };
    }

    public class EntityType : ObjectType<Entity>
    {
        protected override void Configure(
            IObjectTypeDescriptor<Entity> descriptor)
        {
            descriptor
                .ImplementsNode()
                .IdField(t => t.Id)
                .ResolveNode((_, id) => Task.FromResult<Entity?>(new Entity { Name = id }));
        }
    }

    public class Entity
    {
        public string Id
        {
            get => Name;
            set => Name = value;
        }

        public required string Name { get; set; }
    }

    public class EntityResolvers
    {
        [UpperCase]
        public static Entity GetEntity(string id) => new() { Name = id };
    }

    public class UpperCaseDirectiveType : DirectiveType
    {
        protected override void Configure(IDirectiveTypeDescriptor descriptor)
        {
            descriptor.Name("upperCase");
            descriptor.Location(DirectiveLocation.FieldDefinition);
            descriptor.Use((next, _) => async context =>
            {
                await next(context);

                if (context.Result is Entity entity)
                {
                    entity.Name = entity.Name.ToUpperInvariant();
                }
            });
        }
    }

    public class UpperCaseAttribute : ObjectFieldDescriptorAttribute
    {
        protected override void OnConfigure(
            IDescriptorContext context,
            IObjectFieldDescriptor descriptor,
            MemberInfo? member)
            => descriptor.Directive("upperCase");
    }

    public class Entity2
    {
        public string Id => Name;
        public required string Name { get; set; }

        public static Entity2 Get(string id) => new() { Name = id };
    }

    [Node]
    public class Entity3 : EntityBase, IResolvable<Entity3>
    {
        public string? Message { get; set; }
    }

    public class EntityBase
    {
        public int Id { get; set; }
    }

    public interface IResolvable<T> where T : EntityBase, new()
    {
        static Task<T> GetAsync(int id) => Task.FromResult(new T { Id = id });
    }

    [Node]
    [ExtendObjectType(typeof(Entity))]

    public class EntityExtension
    {
        public static Entity GetEntity(string id) => new() { Name = id };
    }

    [Node]
    [ExtendObjectType(typeof(Entity))]
    public class EntityExtension2
    {
        [NodeResolver]
        public static Entity Foo(string id) => new() { Name = id };
    }

    [Node]
    [ExtendObjectType(typeof(Entity))]
    public class EntityExtensionWithNonIdArgument
    {
        [NodeResolver]
        public static Entity Foo(string userId) => new() { Name = userId };
    }

    [Node]
    [ExtendObjectType(typeof(Entity))]
    public class EntityExtension3
    {
        [NodeResolver]
        public static Entity Foo(string id) => new() { Name = id };
    }

    [Node]
    [ExtendObjectType(typeof(Entity))]
    public class EntityExtension4
    {
        public static Entity GetEntity(string id) => new() { Name = id };
    }

    [Node]
    [ExtendObjectType(typeof(Entity))]
    public class EntityExtension5
    {
        [NodeResolver]
        public static Entity GetEntity(string id, ISelection selection)
        {
            selection.AsSelector<Entity>();

            return new Entity { Name = id };
        }
    }

    [Node]
    [ExtendObjectType(typeof(Entity2))]
    public class Entity2Extension1
    {
        [NodeResolver]
        public static Entity2 GetEntity2(string id, ISelection selection)
        {
            selection.AsSelector<Entity2>();

            return new Entity2 { Name = id };
        }
    }

    public class QueryEntityRenamed
    {
        public EntityNoId GetEntity(int id)
            => new EntityNoId { Data = id };
    }

    public class EntityNoId
    {
        public int Data { get; set; }
    }

    [Node]
    [ExtendObjectType(typeof(EntityNoId))]
    public class EntityExtensionRenamingId
    {
        public int GetId([Parent] EntityNoId entity)
            => entity.Data;

        [NodeResolver]
        public EntityNoId GetEntity(int id)
            => new() { Data = id };
    }
}
#pragma warning restore RCS1102 // Make class static
