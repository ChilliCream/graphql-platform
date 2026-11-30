using HotChocolate.Execution;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Types.Relay;

public class NodeIdSerializerTests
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
            .BuildRequestExecutorAsync();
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
            .BuildRequestExecutorAsync();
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
            .BuildRequestExecutorAsync();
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
}
