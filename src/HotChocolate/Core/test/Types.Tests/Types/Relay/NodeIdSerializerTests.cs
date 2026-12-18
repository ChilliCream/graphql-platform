using HotChocolate.Execution;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Types.Relay;

public sealed class NodeIdSerializerTests
{
    [Fact]
    public void Registered_NodeIdSerializer_Should_Not_Be_Overwritten_By_AddGlobalObjectIdentification()
    {
        // arrange
        var provider = new ServiceCollection()
            .AddGraphQL()
            .AddLegacyNodeIdSerializer()
            .AddGlobalObjectIdentification()
            .Services.BuildServiceProvider();

        // act
        var serializer = provider.GetRequiredService<INodeIdSerializer>();

        // assert
        Assert.IsType<LegacyNodeIdSerializer>(serializer);
    }

    [Fact]
    public void
        Registered_DefaultNodeIdSerializer_With_OutputNewIdFormat_Should_Not_Be_Overwritten_By_AddGlobalObjectIdentification()
    {
        // arrange
        var provider = new ServiceCollection()
            .AddGraphQL()
            .AddDefaultNodeIdSerializer(outputNewIdFormat: false)
            .AddGlobalObjectIdentification()
            .Services.BuildServiceProvider();

        // act
        var serializer = provider.GetRequiredService<INodeIdSerializer>();
        var serializedId = serializer.Format("Foo", 32);

        // assert
        Assert.Equal("Rm9vCmkzMg==", serializedId);
    }

    [Fact]
    public async Task
        AddLegacyNodeIdSerializer_Should_RejectIdsOver1024Characters_When_MaxIdLengthIsOmitted()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddLegacyNodeIdSerializer()
            .AddQueryType(d => d.Name("Query").Field("foo").Resolve("bar"))
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);
        var serializer = executor.Schema.Services.GetRequiredService<INodeIdSerializer>();

        // act
        var exception = Assert.Throws<IdSerializationException>(
            () => serializer.Parse(new string('A', 1_028), typeof(string)));

        // assert
        var error = Assert.Single(exception.Errors);
        Assert.Equal("Unable to decode the id string.", error.Message);
    }

    [Fact]
    public async Task AddLegacyNodeIdSerializer_Should_ParseLongerIds_When_MaxIdLengthIsRaised()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddLegacyNodeIdSerializer(maxIdLength: 4_096)
            .AddQueryType(d => d.Name("Query").Field("foo").Resolve("bar"))
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);
        var serializer = executor.Schema.Services.GetRequiredService<INodeIdSerializer>();
        var id = serializer.Format("Foo", new string('a', 1_500));

        // act
        var nodeId = serializer.Parse(id, typeof(string));

        // assert
        Assert.Equal(new string('a', 1_500), nodeId.InternalId);
    }

    [Fact]
    public async Task
        AddLegacyNodeIdSerializer_Should_ParseIdOf128Characters_When_MaxIdLengthIs128()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddLegacyNodeIdSerializer(maxIdLength: 128)
            .AddQueryType(d => d.Name("Query").Field("foo").Resolve("bar"))
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);
        var serializer = executor.Schema.Services.GetRequiredService<INodeIdSerializer>();
        var id = serializer.Format("Foo", new string('a', 91));
        Assert.Equal(128, id.Length);

        // act
        var nodeId = serializer.Parse(id, typeof(string));

        // assert
        Assert.Equal(new string('a', 91), nodeId.InternalId);
    }

    [Fact]
    public void AddLegacyNodeIdSerializer_Should_Throw_When_MaxIdLengthIsLessThan128()
    {
        // arrange
        var builder = new ServiceCollection().AddGraphQL();

        // act
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => builder.AddLegacyNodeIdSerializer(maxIdLength: 127));

        // assert
        Assert.Equal("maxIdLength", exception.ParamName);
    }

    [Fact]
    public async Task Execute_Should_ResolveGuidNode_When_IdIsInNewFormatAndOutputNewIdFormatIsFalse()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddDefaultNodeIdSerializer(outputNewIdFormat: false)
            .AddGlobalObjectIdentification()
            .AddQueryType<GuidNodeQuery>()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        // new format ID: Checkout:<16 raw guid bytes>
        var result = await executor.ExecuteAsync(
            """
            {
              node(id: "Q2hlY2tvdXQ6W62PD8vZn0ahZXCGdyiVDg==") {
                id
              }
              echoCheckoutId(id: "Q2hlY2tvdXQ6W62PD8vZn0ahZXCGdyiVDg==")
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        // the node id is returned in the legacy format: Checkout\ng<32 hex chars>
        result.ToJson().MatchInlineSnapshot(
            """
            {
              "data": {
                "node": {
                  "id": "Q2hlY2tvdXQKZzBmOGZhZDViZDljYjQ2OWZhMTY1NzA4Njc3Mjg5NTBl"
                },
                "echoCheckoutId": "0f8fad5b-d9cb-469f-a165-70867728950e"
              }
            }
            """);
    }

    public class GuidNodeQuery
    {
        [NodeResolver]
        public Checkout GetCheckoutById(Guid id) => new(id);

        public Guid EchoCheckoutId([ID(nameof(Checkout))] Guid id) => id;
    }

    public sealed class Checkout(Guid id)
    {
        public Guid Id { get; } = id;
    }
}
