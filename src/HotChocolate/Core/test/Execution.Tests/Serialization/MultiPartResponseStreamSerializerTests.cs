using System.IO.Pipelines;
using HotChocolate.StarWars;
using HotChocolate.Transport.Formatters;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace HotChocolate.Execution.Serialization;

public sealed class MultiPartResponseStreamSerializerTests
{
    [Fact]
    public async Task Serialize_Response_Stream()
    {
        // arrange
        var result =
            await new ServiceCollection()
                .AddStarWarsRepositories()
                .AddGraphQL()
                .AddStarWarsTypes()
                .ModifyOptions(
                    o =>
                    {
                        o.EnableDefer = true;
                        o.EnableStream = true;
                    })
                .ModifyRequestOptions(o => o.IncludeExceptionDetails = true)
                .ExecuteRequestAsync(
                    """
                    {
                        hero(episode: NEW_HOPE) {
                            id
                            ... @defer(label: "friends") {
                                friends {
                                    nodes {
                                        id
                                        name
                                    }
                                }
                            }
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        IResponseStream stream = Assert.IsType<ResponseStream>(result);

        var memoryStream = new MemoryStream();
        var serializer = new MultiPartResultFormatter();
        var writer = PipeWriter.Create(memoryStream, new StreamPipeWriterOptions(leaveOpen: true));

        // act
        await serializer.FormatAsync(stream, writer, ExecutionResultFormatFlags.None, CancellationToken.None);
        await writer.CompleteAsync();

        // assert
        memoryStream.Seek(0, SeekOrigin.Begin);
        (await new StreamReader(memoryStream).ReadToEndAsync(TestContext.Current.CancellationToken)).MatchSnapshot();
    }

    [Fact]
    public async Task Serialize_ResponseStream_Is_Null()
    {
        // arrange
        var serializer = new MultiPartResultFormatter();
        var stream = new Mock<PipeWriter>();

        // act
        ValueTask Action() => serializer.FormatAsync(
            null!, stream.Object, ExecutionResultFormatFlags.None, CancellationToken.None);

        // assert
        await Assert.ThrowsAsync<ArgumentNullException>(async () => await Action());
    }

    [Fact]
    public async Task Serialize_OutputStream_Is_Null()
    {
        // arrange
        var serializer = new MultiPartResultFormatter();
        var stream = new Mock<IResponseStream>();

        // act
        ValueTask Action() => serializer.FormatAsync(
            stream.Object, null!, ExecutionResultFormatFlags.None, CancellationToken.None);

        // assert
        await Assert.ThrowsAsync<ArgumentNullException>(async () => await Action());
    }
}
