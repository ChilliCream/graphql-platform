using System.Text;
using HotChocolate.Execution;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Types.Relay;

public sealed class NodeFieldSupportTests
{
    [Fact]
    public async Task Node_Resolve_Separated_Resolver()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddGlobalObjectIdentification()
                .AddQueryType<Foo>()
                .AddObjectType<Bar>(d => d
                    .ImplementsNode()
                    .IdField(t => t.Id)
                    .ResolveNodeWith<BarResolver>(t => t.GetBarAsync(null!)))
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ node(id: \"QmFyOjEyMw==\") { id } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Nodes_Get_Single()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .ModifyCostOptions(o => o.DefaultListSize = 1)
                .AddGlobalObjectIdentification()
                .AddQueryType<Foo>()
                .AddObjectType<Bar>(d => d
                    .ImplementsNode()
                    .IdField(t => t.Id)
                    .ResolveNodeWith<BarResolver>(t => t.GetBarAsync(null!)))
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ nodes(ids: \"QmFyOjEyMw==\") { id } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Tow_Many_Nodes()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .ModifyCostOptions(o => o.DefaultListSize = 1)
                .AddGlobalObjectIdentification(o => o.MaxAllowedNodeBatchSize = 1)
                .AddQueryType<Foo>()
                .AddObjectType<Bar>(d => d
                    .ImplementsNode()
                    .IdField(t => t.Id)
                    .ResolveNodeWith<BarResolver>(t => t.GetBarAsync(null!)))
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ nodes(ids: [\"QmFyOjEyMw==\", \"QmFyOjEyMw==\"]) { id } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Nodes_Should_AwaitStartedNodeResolvers_When_LaterIdIsInvalid()
    {
        // arrange
        var completed = false;

        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .ModifyCostOptions(o => o.DefaultListSize = 1)
                .AddGlobalObjectIdentification()
                .AddQueryType<Foo>()
                .AddObjectType<Bar>(d => d
                    .ImplementsNode()
                    .IdField(t => t.Id)
                    .ResolveNode(async (_, id) =>
                    {
                        await Task.Delay(250);
                        completed = true;
                        return new Bar { Id = id };
                    }))
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        await executor.ExecuteAsync(
            "{ nodes(ids: [\"QmFyOjEyMw==\", \"%%%\"]) { id } }",
            TestContext.Current.CancellationToken);

        // assert
        Assert.True(completed);
    }

    [Fact]
    public async Task Nodes_Get_Many()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .ModifyCostOptions(o => o.DefaultListSize = 1)
                .AddGlobalObjectIdentification()
                .AddQueryType<Foo>()
                .AddObjectType<Bar>(d => d
                    .ImplementsNode()
                    .IdField(t => t.Id)
                    .ResolveNodeWith<BarResolver>(t => t.GetBarAsync(null!)))
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ nodes(ids: [\"QmFyOjEyMw==\", \"QmFyOjEyMw==\"]) { id } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Node_Resolve_Parent_Id()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddGlobalObjectIdentification()
                .AddQueryType(
                    x => x.Name("Query")
                        .Field("childs")
                        .Resolve(new Child { Id = "123" }))
                .AddObjectType<Child>(d => d
                    .ImplementsNode()
                    .IdField(t => t.Id)
                    .ResolveNode((_, id) => Task.FromResult<Child?>(new Child { Id = id })))
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ childs { id } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Node_Resolve_Separated_Resolver_ImplicitId()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddGlobalObjectIdentification()
                .AddQueryType<Foo>()
                .AddObjectType<Bar>(d => d
                    .ImplementsNode()
                    .ResolveNodeWith<BarResolver>(t => t.GetBarAsync(null!)))
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ node(id: \"QmFyOjEyMw==\") { id } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Node_Resolve_Implicit()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddGlobalObjectIdentification()
                .AddQueryType<Foo1>()
                .ModifyRequestOptions(o => o.IncludeExceptionDetails = true)
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ node(id: \"QmFyOjEyMw==\") { id } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Node_Resolve_Implicit_Resolver()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddGlobalObjectIdentification()
                .AddQueryType<Bar5>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ node(id: \"QmFyOjEyMw==\") { id } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Node_Resolve_Implicit_Named_Resolver()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddGlobalObjectIdentification()
                .AddQueryType<Foo2>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ node(id: \"QmFyOjEyMw==\") { id } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Node_Resolve_Implicit_Inherited_Resolver()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddGlobalObjectIdentification()
                .AddQueryType<Foo6>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ node(id: \"QmFyOjEyMw==\") { id } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Node_Resolve_Implicit_External_Resolver()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddGlobalObjectIdentification()
                .AddQueryType<Foo3>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ node(id: \"QmFyOjEyMw==\") { id } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Node_Resolve_Implicit_ExternalInheritedStatic_Resolver()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddGlobalObjectIdentification()
                .AddQueryType<Foo7>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ node(id: \"QmFyOjEyMw==\") { id } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Node_Resolve_Implicit_ExternalInheritedInstance_Resolver()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddGlobalObjectIdentification()
                .AddQueryType<Foo8>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ node(id: \"QmFyOjEyMw==\") { id } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Node_Resolve_Implicit_ExternalDefinedOnInterface_Resolver()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddSingleton<IBar9Resolver, Bar9Resolver>()
            .AddGraphQL()
            .AddGlobalObjectIdentification()
            .AddQueryType<Foo9>()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ node(id: \"QmFyOjEyMw==\") { id } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Node_Resolve_Implicit_Custom_IdField()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddGlobalObjectIdentification()
                .AddQueryType<Foo4>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync(
            "{ node(id: \"QmFyOjEyMw==\") { id } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Node_Should_ReportFirst128TypeNameCharacters_When_TypeHasNoNodeResolver()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddGlobalObjectIdentification()
                .AddQueryType<Foo>()
                .AddObjectType<Bar>(d => d
                    .ImplementsNode()
                    .IdField(t => t.Id)
                    .ResolveNodeWith<BarResolver>(t => t.GetBarAsync(null!)))
                .BuildRequestExecutorAsync(
                    cancellationToken: TestContext.Current.CancellationToken);
        var id = Convert.ToBase64String(Encoding.UTF8.GetBytes(new string('A', 200) + ":123"));

        // act
        var result = await executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query($id: ID!) { node(id: $id) { id } }")
                .SetVariableValues(new Dictionary<string, object?> { ["id"] = id })
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        var error = Assert.Single(result.ExpectOperationResult().Errors);
        Assert.Equal(
            "There is no node resolver registered for type '" + new string('A', 128) + "...'.",
            error.Message);
    }

    public class Foo
    {
        public Bar Bar { get; set; } = new() { Id = "123" };
    }

    public class Bar
    {
        public required string Id { get; set; }
    }

    public class BarResolver
    {
        public Task<Bar> GetBarAsync(string id) => Task.FromResult(new Bar { Id = id });
    }

    public class Foo1
    {
        public Bar1 Bar { get; set; } = new() { Id = "123" };
    }

    [ObjectType("Bar")]
    [Node]
    public class Bar1
    {
        public required string Id { get; set; }

        public static Bar1 GetBar1(string id) => new() { Id = id };
    }

    public class Foo2
    {
        public Bar2 Bar { get; set; } = new() { Id = "123" };
    }

    [ObjectType("Bar")]
    [Node(NodeResolver = nameof(GetFoo))]
    public class Bar2
    {
        public required string Id { get; set; }

        public static Bar2 GetFoo(string id) => new() { Id = id };
    }

    public class Foo3
    {
        public Bar3 Bar { get; set; } = new() { Id = "123" };
    }

    [ObjectType("Bar")]
    [Node(NodeResolverType = typeof(Bar3Resolver))]
    public class Bar3
    {
        public required string Id { get; set; }
    }

    public static class Bar3Resolver
    {
        public static Bar3 GetBar3(string id) => new() { Id = id };
    }

    public class Foo4
    {
        public Bar4 Bar { get; set; } = new() { Id1 = "123" };
    }

    [ObjectType("Bar")]
    [Node(
        IdField = nameof(Id1),
        NodeResolver = nameof(GetFoo))]
    public class Bar4
    {
        public required string Id1 { get; set; }

        public static Bar2 GetFoo(string id) => new() { Id = id };
    }

    [ObjectType("Bar")]
    [Node]
    public class Bar5
    {
        public required string Id { get; set; }

        public static Bar5 Get(string id) => new() { Id = id };
    }

    public class Foo6
    {
        public Bar6 Bar { get; set; } = new() { Id = "123" };
    }

    public abstract class Bar6Base<T> where T : Bar6Base<T>, new()
    {
        public string? Id { get; set; }

        public static T Get(string id) => new() { Id = id };
    }

    [ObjectType("Bar")]
    [Node]
    public class Bar6 : Bar6Base<Bar6>;

    public class Foo7
    {
        public Bar7 Bar { get; set; } = new() { Id = "123" };
    }

    [ObjectType("Bar")]
    [Node(NodeResolverType = typeof(Bar7Resolver))]
    public class Bar7
    {
        public required string Id { get; set; }
    }

    public abstract class Bar7ResolverBase
    {
        public static Bar7 GetBar7(string id) => new() { Id = id };
    }

    public class Bar7Resolver : Bar7ResolverBase;

    public class Foo8
    {
        public Bar8 Bar { get; set; } = new() { Id = "123" };
    }

    [ObjectType("Bar")]
    [Node(NodeResolverType = typeof(Bar8Resolver))]
    public class Bar8
    {
        public required string Id { get; set; }
    }

    public class Bar8ResolverBase
    {
        public Bar8 GetBar8(string id) => new() { Id = id };
    }

    public class Bar8Resolver : Bar8ResolverBase;

    public class Foo9
    {
        public Bar9 Bar { get; set; } = new() { Id = "123" };
    }

    [ObjectType("Bar")]
    [Node(NodeResolverType = typeof(IBar9Resolver))]
    public class Bar9
    {
        public required string Id { get; set; }
    }

    public interface IBar9Resolver
    {
        Bar9 GetBar9(string id);
    }

    public class Bar9Resolver : IBar9Resolver
    {
        public Bar9 GetBar9(string id) => new() { Id = id };
    }

    public class Parent
    {
        public required string Id { get; set; }
    }

    public class Child : Parent;
}
