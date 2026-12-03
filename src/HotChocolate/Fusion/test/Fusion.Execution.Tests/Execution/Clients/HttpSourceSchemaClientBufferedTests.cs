using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using HotChocolate.Buffers;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Transport.Http;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Execution.Clients;

public sealed class HttpSourceSchemaClientBufferedTests : SourceSchemaClientTestBase
{
    private const string JsonLines = "application/jsonl";

    [Fact]
    public async Task ExecuteBufferedAsync_Should_MatchExecuteAsync_When_RequestHasOneVariableSet()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            "application/json",
            """{"data":{"field":"a"}}""");
        var context = fixture.CreateContext();
        var request = CreateRequest(fixture.RootNode, variableCount: 1);

        // act
        var streamed = await ExecuteStreamedAsync(client, context, request);
        var buffered = await ExecuteBufferedAsync(client, context, request);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(["""0 [0] {"field":"a"}"""]);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_Should_MatchExecuteAsync_When_VariableBatchResultsArriveOutOfOrder()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            JsonLines,
            """{"variableIndex":2,"data":{"field":"c"}}""",
            """{"variableIndex":0,"data":{"field":"a"}}""",
            """{"variableIndex":1,"data":{"field":"b"}}""");
        var context = fixture.CreateContext();
        var request = CreateRequest(fixture.RootNode, variableCount: 3);

        // act
        var streamed = await ExecuteStreamedAsync(client, context, request);
        var buffered = await ExecuteBufferedAsync(client, context, request);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            """0 [2] {"field":"c"}""",
            """0 [0] {"field":"a"}""",
            """0 [1] {"field":"b"}"""
        ]);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_Should_FanOutErrorResult_When_VariableIndexIsMissing()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            JsonLines,
            """{"variableIndex":1,"data":{"field":"b"}}""",
            """{"errors":[{"message":"broken"}]}""",
            """{"variableIndex":2,"data":{"field":"c"}}""");
        var context = fixture.CreateContext();
        var request = CreateRequest(fixture.RootNode, variableCount: 3);

        // act
        var streamed = await ExecuteStreamedAsync(client, context, request);
        var buffered = await ExecuteBufferedAsync(client, context, request);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            """0 [1] {"field":"b"}""",
            "0 [0] errors",
            "0 [1] errors",
            "0 [2] errors"
        ]);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_Should_FanOutSourceErrors_When_IndexlessResultHasNullData()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            JsonLines,
            """{"variableIndex":1,"data":{"field":"b"}}""",
            """{"data":null,"errors":[{"message":"broken"}]}""");
        var context = fixture.CreateContext();
        var request = CreateRequest(fixture.RootNode, variableCount: 3);

        // act
        var streamed = await ExecuteStreamedAsync(client, context, request);
        var buffered = await ExecuteBufferedAsync(client, context, request);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            """0 [1] {"field":"b"}""",
            "0 [0] errors",
            "0 [1] errors",
            "0 [2] errors"
        ]);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_Should_FailEveryVariableSet_When_IndexlessResultHasNeitherDataNorErrors()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            JsonLines,
            """{"variableIndex":0,"data":{"field":"a"}}""",
            "{}");
        var context = fixture.CreateContext();
        var request = CreateRequest(fixture.RootNode, variableCount: 3);

        // act
        var streamed = await ExecuteStreamedAsync(client, context, request);
        var buffered = await ExecuteBufferedAsync(client, context, request);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            """0 [0] {"field":"a"}""",
            "InvalidOperationException: The batch response contains a result without a variableIndex."
        ]);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_Should_FailEveryVariableSet_When_VariableIndexIsOutOfRange()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            JsonLines,
            """{"variableIndex":0,"data":{"field":"a"}}""",
            """{"variableIndex":8,"data":{"field":"b"}}""",
            """{"variableIndex":2,"data":{"field":"c"}}""");
        var context = fixture.CreateContext();
        var request = CreateRequest(fixture.RootNode, variableCount: 3);

        // act
        var streamed = await ExecuteStreamedAsync(client, context, request);
        var buffered = await ExecuteBufferedAsync(client, context, request);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            """0 [0] {"field":"a"}""",
            "InvalidOperationException: The batch response contains an out-of-range variableIndex '8'."
        ]);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_Should_FailEveryVariableSet_When_VariableIndexIsRepeated()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            JsonLines,
            """{"variableIndex":0,"data":{"field":"a"}}""",
            """{"variableIndex":1,"data":{"field":"b"}}""",
            """{"variableIndex":1,"data":{"field":"x"}}""",
            """{"variableIndex":2,"data":{"field":"c"}}""");
        var context = fixture.CreateContext();
        var request = CreateRequest(fixture.RootNode, variableCount: 3);

        // act
        var streamed = await ExecuteStreamedAsync(client, context, request);
        var buffered = await ExecuteBufferedAsync(client, context, request);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            """0 [0] {"field":"a"}""",
            """0 [1] {"field":"b"}""",
            "InvalidOperationException: The batch response answers the variableIndex '1' more than once."
        ]);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_Should_MatchExecuteAsync_When_VariableBatchHasMoreThanSixtyFourSets()
    {
        // arrange
        const int count = 70;
        var indexes = Enumerable.Range(0, count).Reverse().ToArray();
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            JsonLines,
            CreateVariableIndexDocuments(indexes));
        var context = fixture.CreateContext();
        var request = CreateRequest(fixture.RootNode, variableCount: count);

        // act
        var streamed = await ExecuteStreamedAsync(client, context, request);
        var buffered = await ExecuteBufferedAsync(client, context, request);

        // assert
        Assert.Equal(streamed, buffered);
        Assert.Equal(indexes.Select(i => $$"""0 [{{i}}] {"field":"{{i}}"}"""), buffered);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_Should_FailEveryVariableSet_When_VariableIndexIsRepeatedBeyondSixtyFourSets()
    {
        // arrange
        const int count = 70;
        var indexes = Enumerable.Range(0, 69).Append(68).Append(69).ToArray();
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            JsonLines,
            CreateVariableIndexDocuments(indexes));
        var context = fixture.CreateContext();
        var request = CreateRequest(fixture.RootNode, variableCount: count);

        // act
        var streamed = await ExecuteStreamedAsync(client, context, request);
        var buffered = await ExecuteBufferedAsync(client, context, request);

        // assert
        Assert.Equal(streamed, buffered);
        Assert.Equal(
            Enumerable.Range(0, 69)
                .Select(i => $$"""0 [{{i}}] {"field":"{{i}}"}""")
                .Append("InvalidOperationException: The batch response answers the variableIndex '68' more than once."),
            buffered);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_Should_FailEveryVariableSet_When_DataResultHasNoVariableIndex()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            JsonLines,
            """{"variableIndex":0,"data":{"field":"a"}}""",
            """{"data":{"field":"b"}}""",
            """{"variableIndex":2,"data":{"field":"c"}}""");
        var context = fixture.CreateContext();
        var request = CreateRequest(fixture.RootNode, variableCount: 3);

        // act
        var streamed = await ExecuteStreamedAsync(client, context, request);
        var buffered = await ExecuteBufferedAsync(client, context, request);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            """0 [0] {"field":"a"}""",
            "InvalidOperationException: The batch response contains a result without a variableIndex."
        ]);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_Should_FailEveryVariableSet_When_VariableSetIsUnanswered()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            JsonLines,
            """{"variableIndex":0,"data":{"field":"a"}}""",
            """{"variableIndex":2,"data":{"field":"c"}}""");
        var context = fixture.CreateContext();
        var request = CreateRequest(fixture.RootNode, variableCount: 3);

        // act
        var streamed = await ExecuteStreamedAsync(client, context, request);
        var buffered = await ExecuteBufferedAsync(client, context, request);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            """0 [0] {"field":"a"}""",
            """0 [2] {"field":"c"}""",
            "InvalidOperationException: The batch response does not answer the variableIndex '1'."
        ]);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_Should_FanOutErrorResult_When_OperationBatchReturnsTooManyResults()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.RequestBatching,
            JsonLines,
            """{"data":{"field":"a"}}""",
            """{"data":{"field":"b"}}""",
            """{"errors":[{"message":"unexpected"}]}""");
        var context = fixture.CreateContext();
        var request = CreateRequest(fixture.RootNode, variableCount: 2);

        // act
        var streamed = await ExecuteStreamedAsync(client, context, request);
        var buffered = await ExecuteBufferedAsync(client, context, request);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            """0 [0] {"field":"a"}""",
            """0 [1] {"field":"b"}""",
            "0 [0] errors",
            "0 [1] errors"
        ]);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_Should_MatchExecuteAsync_When_OperationBatchResultsArriveOutOfOrder()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.RequestBatching,
            JsonLines,
            """{"requestIndex":2,"data":{"field":"c"}}""",
            """{"requestIndex":0,"data":{"field":"a"}}""",
            """{"requestIndex":1,"data":{"field":"b"}}""");
        var context = fixture.CreateContext();
        var request = CreateRequest(fixture.RootNode, variableCount: 3);

        // act
        var streamed = await ExecuteStreamedAsync(client, context, request);
        var buffered = await ExecuteBufferedAsync(client, context, request);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            """0 [2] {"field":"c"}""",
            """0 [0] {"field":"a"}""",
            """0 [1] {"field":"b"}"""
        ]);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_Should_FanOutErrorResult_When_RequestIndexDisappears()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.RequestBatching,
            JsonLines,
            """{"requestIndex":1,"data":{"field":"b"}}""",
            """{"errors":[{"message":"broken"}]}""");
        var context = fixture.CreateContext();
        var request = CreateRequest(fixture.RootNode, variableCount: 2);

        // act
        var streamed = await ExecuteStreamedAsync(client, context, request);
        var buffered = await ExecuteBufferedAsync(client, context, request);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            """0 [1] {"field":"b"}""",
            "0 [0] errors",
            "0 [1] errors"
        ]);
    }

    [Fact]
    public async Task ExecuteAsync_Should_MapResultsByRequestIndex_When_UploadSendsOperationBatch()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            JsonLines,
            """{"requestIndex":1,"data":{"field":"b"}}""",
            """{"requestIndex":0,"data":{"field":"a"}}""");
        using var memory = new ChunkedArrayWriter();
        var context = fixture.CreateContext();
        context.RequestContext.Features.Set<IFileLookup>(new EmptyFileLookup());
        var request = CreateUploadRequest(fixture.RootNode, memory, variableCount: 2);

        // act
        var results = await ExecuteStreamedAsync(client, context, request);

        // assert
        results.MatchInlineSnapshots(
        [
            """0 [1] {"field":"b"}""",
            """0 [0] {"field":"a"}"""
        ]);
    }

    [Fact]
    public async Task ExecuteAsync_Should_FanOutErrorResult_When_UploadBatchResultHasNoRequestIndex()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            JsonLines,
            """{"errors":[{"message":"broken"}]}""");
        using var memory = new ChunkedArrayWriter();
        var context = fixture.CreateContext();
        context.RequestContext.Features.Set<IFileLookup>(new EmptyFileLookup());
        var request = CreateUploadRequest(fixture.RootNode, memory, variableCount: 2);

        // act
        var results = await ExecuteStreamedAsync(client, context, request);

        // assert
        results.MatchInlineSnapshots(
        [
            "0 [0] errors",
            "0 [1] errors"
        ]);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_Should_DeliverReadResultsThenThrow_When_ResponseFailsMidStream()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            static () => new FailingStream(
                CreateJsonLines(
                    """{"variableIndex":0,"data":{"field":"a"}}""",
                    """{"variableIndex":1,"data":{"field":"b"}}""")),
            JsonLines);
        var context = fixture.CreateContext();
        var request = CreateRequest(fixture.RootNode, variableCount: 3);

        // act
        var streamed = await ExecuteStreamedAsync(client, context, request);
        var buffered = await ExecuteBufferedAsync(client, context, request);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            """0 [0] {"field":"a"}""",
            """0 [1] {"field":"b"}""",
            "IOException: The connection was reset."
        ]);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_Should_StopReadingAndDisposeResponse_When_SinkDeclinesResult()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        var stream = new TrackingStream(
            CreateJsonLines(
                """{"variableIndex":0,"data":{"field":"a"}}""",
                """{"variableIndex":1,"data":{"field":"b"}}"""));
        await using var client = CreateClient(SourceSchemaClientCapabilities.Default, () => stream, JsonLines);
        var context = fixture.CreateContext();
        var request = CreateRequest(fixture.RootNode, variableCount: 2);
        var sink = new RecordingSink(stopAfter: 1);

        // act
        await client.ExecuteBufferedAsync(context, request, sink, TestContext.Current.CancellationToken);

        // assert
        new { ReceivedResults = sink.Format(), StreamDisposed = stream.IsDisposed }.MatchInlineSnapshot(
            """
            {
              "ReceivedResults": [
                "0 [0] {\"field\":\"a\"}"
              ],
              "StreamDisposed": true
            }
            """);
        sink.DisposeResults();
    }

    [Fact]
    public async Task ExecuteBatchBufferedAsync_Should_MatchExecuteBatchAsync_When_ResultsCarryRequestIndex()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            JsonLines,
            """{"requestIndex":1,"data":{"field":"b"}}""",
            """{"requestIndex":0,"data":{"field":"a"}}""");
        var context = fixture.CreateContext();
        var requests = ImmutableArray.Create(
            CreateRequest(fixture.RootNode, variableCount: 0),
            CreateRequest(fixture.RootNode, variableCount: 0));

        // act
        var streamed = await ExecuteBatchStreamedAsync(client, context, requests);
        var buffered = await ExecuteBatchBufferedAsync(client, context, requests);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            """1 root {"field":"b"}""",
            """0 root {"field":"a"}"""
        ]);
    }

    [Fact]
    public async Task ExecuteBatchBufferedAsync_Should_MatchExecuteBatchAsync_When_BatchHasOneRequest()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            JsonLines,
            """{"variableIndex":1,"data":{"field":"b"}}""",
            """{"variableIndex":0,"data":{"field":"a"}}""");
        var context = fixture.CreateContext();
        var requests = ImmutableArray.Create(CreateRequest(fixture.RootNode, variableCount: 2));

        // act
        var streamed = await ExecuteBatchStreamedAsync(client, context, requests);
        var buffered = await ExecuteBatchBufferedAsync(client, context, requests);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            """0 [1] {"field":"b"}""",
            """0 [0] {"field":"a"}"""
        ]);
    }

    [Fact]
    public async Task ExecuteBatchBufferedAsync_Should_MapResultToEveryRequest_When_RequestIndexIsMissing()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            JsonLines,
            """{"errors":[{"message":"broken"}]}""");
        var context = fixture.CreateContext();
        var requests = ImmutableArray.Create(
            CreateRequest(fixture.RootNode, variableCount: 0),
            CreateRequest(fixture.RootNode, variableCount: 2));

        // act
        var streamed = await ExecuteBatchStreamedAsync(client, context, requests);
        var buffered = await ExecuteBatchBufferedAsync(client, context, requests);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            "0 root errors",
            "1 [0] errors"
        ]);
    }

    [Fact]
    public async Task ExecuteBatchBufferedAsync_Should_MapResultToEveryRequest_When_IndexlessResultHasNullData()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            JsonLines,
            """{"data":null,"errors":[{"message":"broken"}]}""");
        var context = fixture.CreateContext();
        var requests = ImmutableArray.Create(
            CreateRequest(fixture.RootNode, variableCount: 0),
            CreateRequest(fixture.RootNode, variableCount: 2));

        // act
        var streamed = await ExecuteBatchStreamedAsync(client, context, requests);
        var buffered = await ExecuteBatchBufferedAsync(client, context, requests);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            "0 root errors",
            "1 [0] errors"
        ]);
    }

    [Fact]
    public async Task ExecuteBatchBufferedAsync_Should_MapResultToEveryVariableSet_When_VariableIndexIsMissing()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            JsonLines,
            """{"requestIndex":1,"data":{"field":"b"}}""",
            """{"requestIndex":0,"errors":[{"message":"broken"}]}""");
        var context = fixture.CreateContext();
        var requests = ImmutableArray.Create(
            CreateRequest(fixture.RootNode, variableCount: 2),
            CreateRequest(fixture.RootNode, variableCount: 0));

        // act
        var streamed = await ExecuteBatchStreamedAsync(client, context, requests);
        var buffered = await ExecuteBatchBufferedAsync(client, context, requests);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            """1 root {"field":"b"}""",
            "0 [0] errors",
            "0 [1] errors"
        ]);
    }

    [Fact]
    public async Task ExecuteBatchBufferedAsync_Should_MapFlattenedRequestIndex_When_VariableBatchingIsNotSupported()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.RequestBatching,
            JsonLines,
            """{"requestIndex":2,"data":{"field":"c"}}""",
            """{"requestIndex":0,"data":{"field":"a"}}""",
            """{"requestIndex":1,"data":{"field":"b"}}""");
        var context = fixture.CreateContext();
        var requests = ImmutableArray.Create(
            CreateRequest(fixture.RootNode, variableCount: 2),
            CreateRequest(fixture.RootNode, variableCount: 1));

        // act
        var streamed = await ExecuteBatchStreamedAsync(client, context, requests);
        var buffered = await ExecuteBatchBufferedAsync(client, context, requests);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            """1 [0] {"field":"c"}""",
            """0 [0] {"field":"a"}""",
            """0 [1] {"field":"b"}"""
        ]);
    }

    [Fact]
    public async Task ExecuteBatchBufferedAsync_Should_MapResultsInOrder_When_FlattenedResultsCarryNoRequestIndex()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.RequestBatching,
            JsonLines,
            """{"data":{"field":"a"}}""",
            """{"data":{"field":"b"}}""",
            """{"data":{"field":"c"}}""");
        var context = fixture.CreateContext();
        var requests = ImmutableArray.Create(
            CreateRequest(fixture.RootNode, variableCount: 2),
            CreateRequest(fixture.RootNode, variableCount: 0));

        // act
        var streamed = await ExecuteBatchStreamedAsync(client, context, requests);
        var buffered = await ExecuteBatchBufferedAsync(client, context, requests);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            """0 [0] {"field":"a"}""",
            """0 [1] {"field":"b"}""",
            """1 root {"field":"c"}"""
        ]);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_Should_MapArrayElementsInOrder_When_GraphQLResponseJsonBodyIsArray()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.RequestBatching,
            "application/graphql-response+json",
            """[{"data":{"field":"a"}},{"data":{"field":"b"}},{"data":{"field":"c"}}]""");
        var context = fixture.CreateContext();
        var requests = ImmutableArray.Create(
            CreateRequest(fixture.RootNode, variableCount: 2),
            CreateRequest(fixture.RootNode, variableCount: 0));

        // act
        var buffered = await ExecuteBatchBufferedAsync(client, context, requests);

        // assert
        buffered.MatchInlineSnapshots(
        [
            """0 [0] {"field":"a"}""",
            """0 [1] {"field":"b"}""",
            """1 root {"field":"c"}"""
        ]);
    }

    [Fact]
    public async Task ExecuteBatchBufferedAsync_Should_DeliverPriorResultsThenThrow_When_RequestIndexIsOutOfRange()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            JsonLines,
            """{"requestIndex":0,"data":{"field":"a"}}""",
            """{"requestIndex":5,"data":{"field":"b"}}""");
        var context = fixture.CreateContext();
        var requests = ImmutableArray.Create(
            CreateRequest(fixture.RootNode, variableCount: 0),
            CreateRequest(fixture.RootNode, variableCount: 0));

        // act
        var streamed = await ExecuteBatchStreamedAsync(client, context, requests);
        var buffered = await ExecuteBatchBufferedAsync(client, context, requests);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            """0 root {"field":"a"}""",
            "InvalidOperationException: The batch response contains an invalid requestIndex '5'."
        ]);
    }

    [Fact]
    public async Task ExecuteBatchBufferedAsync_Should_FailTheBatch_When_RequestIndexIsRepeated()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            JsonLines,
            """{"requestIndex":0,"data":{"field":"a"}}""",
            """{"requestIndex":0,"data":{"field":"x"}}""",
            """{"requestIndex":1,"data":{"field":"b"}}""");
        var context = fixture.CreateContext();
        var requests = ImmutableArray.Create(
            CreateRequest(fixture.RootNode, variableCount: 0),
            CreateRequest(fixture.RootNode, variableCount: 0));

        // act
        var streamed = await ExecuteBatchStreamedAsync(client, context, requests);
        var buffered = await ExecuteBatchBufferedAsync(client, context, requests);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            """0 root {"field":"a"}""",
            "InvalidOperationException: The batch response answers the requestIndex '0' more than once."
        ]);
    }

    [Fact]
    public async Task ExecuteBatchBufferedAsync_Should_FailTheBatch_When_NestedVariableSetIsUnanswered()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            JsonLines,
            """{"requestIndex":1,"data":{"field":"c"}}""",
            """{"requestIndex":0,"variableIndex":1,"data":{"field":"b"}}""");
        var context = fixture.CreateContext();
        var requests = ImmutableArray.Create(
            CreateRequest(fixture.RootNode, variableCount: 2),
            CreateRequest(fixture.RootNode, variableCount: 0));

        // act
        var streamed = await ExecuteBatchStreamedAsync(client, context, requests);
        var buffered = await ExecuteBatchBufferedAsync(client, context, requests);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            """1 root {"field":"c"}""",
            """0 [1] {"field":"b"}""",
            "InvalidOperationException: The batch response does not answer the variableIndex '0'."
        ]);
    }

    [Fact]
    public async Task ExecuteBatchAsync_Should_MapRequestIndexToVariableSet_When_UploadBatchIsFlattened()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.Default,
            JsonLines,
            """{"requestIndex":2,"data":{"field":"c"}}""",
            """{"requestIndex":0,"data":{"field":"a"}}""",
            """{"requestIndex":1,"data":{"field":"b"}}""");
        using var memory = new ChunkedArrayWriter();
        var context = fixture.CreateContext();
        context.RequestContext.Features.Set<IFileLookup>(new EmptyFileLookup());
        var requests = ImmutableArray.Create(
            CreateUploadRequest(fixture.RootNode, memory, variableCount: 2),
            CreateUploadRequest(fixture.RootNode, memory, variableCount: 1));

        // act
        var results = await ExecuteBatchStreamedAsync(client, context, requests);

        // assert
        results.MatchInlineSnapshots(
        [
            """1 [0] {"field":"c"}""",
            """0 [0] {"field":"a"}""",
            """0 [1] {"field":"b"}"""
        ]);
    }

    [Fact]
    public async Task ExecuteBatchBufferedAsync_Should_ReportRequestIndex_When_FlattenedIndexIsOutOfRange()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.RequestBatching,
            JsonLines,
            """{"requestIndex":0,"data":{"field":"a"}}""",
            """{"requestIndex":3,"data":{"field":"b"}}""");
        var context = fixture.CreateContext();
        var requests = ImmutableArray.Create(
            CreateRequest(fixture.RootNode, variableCount: 2),
            CreateRequest(fixture.RootNode, variableCount: 1));

        // act
        var streamed = await ExecuteBatchStreamedAsync(client, context, requests);
        var buffered = await ExecuteBatchBufferedAsync(client, context, requests);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            """0 [0] {"field":"a"}""",
            "InvalidOperationException: The batch response contains an invalid requestIndex '3'."
        ]);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_Should_MatchExecuteAsync_When_VariableSetsAreAliasBatched()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.AliasBatching,
            "application/json",
            """{"data":{"_1_field":"b","_0_field":"a"}}""");
        var context = fixture.CreateContext();
        var request = CreateRequest(fixture.RootNode, variableCount: 2, lookupTypeName: "Query");

        // act
        var streamed = await ExecuteStreamedAsync(client, context, request);
        var buffered = await ExecuteBufferedAsync(client, context, request);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            "0 [0] \"a\"",
            "0 [1] \"b\""
        ]);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_Should_StopReadingAndDisposeResponse_When_SinkDeclinesAliasBatchedResult()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        var stream = new TrackingStream(Encoding.UTF8.GetBytes("""{"data":{"_0_field":"a","_1_field":"b"}}"""));
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.AliasBatching,
            () => stream,
            "application/json");
        var context = fixture.CreateContext();
        var request = CreateRequest(fixture.RootNode, variableCount: 2, lookupTypeName: "Query");
        var sink = new RecordingSink(stopAfter: 1);

        // act
        await client.ExecuteBufferedAsync(context, request, sink, TestContext.Current.CancellationToken);

        // assert
        new { ReceivedResults = sink.Format(), StreamDisposed = stream.IsDisposed }.MatchInlineSnapshot(
            """
            {
              "ReceivedResults": [
                "0 [0] \"a\""
              ],
              "StreamDisposed": true
            }
            """);
        sink.DisposeResults();
    }

    [Fact]
    public async Task ExecuteBufferedAsync_Should_FailRequest_When_AliasBatchedResponseNamesUnknownItem()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.AliasBatching,
            "application/json",
            """{"data":{"_0_field":"a","_2_field":"c"}}""");
        var context = fixture.CreateContext();
        var request = CreateRequest(fixture.RootNode, variableCount: 2, lookupTypeName: "Query");

        // act
        var streamed = await ExecuteStreamedAsync(client, context, request);
        var buffered = await ExecuteBufferedAsync(client, context, request);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            "InvalidOperationException: The batched response does not follow the shape of the batched "
                + "request that was sent to the source schema 'A'."
        ]);
    }

    [Fact]
    public async Task ExecuteBatchBufferedAsync_Should_MatchExecuteBatchAsync_When_OperationsAreAliasBatched()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            SourceSchemaClientCapabilities.AliasBatching,
            "application/json",
            """{"data":{"_0_field":"a","_1_field":"b","_2_field":"c"}}""");
        var context = fixture.CreateContext();
        var requests = ImmutableArray.Create(
            CreateRequest(fixture.RootNode, variableCount: 2, lookupTypeName: "Query"),
            CreateRequest(fixture.RootNode, variableCount: 1, lookupTypeName: "Query"));

        // act
        var streamed = await ExecuteBatchStreamedAsync(client, context, requests);
        var buffered = await ExecuteBatchBufferedAsync(client, context, requests);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            "0 [0] \"a\"",
            "0 [1] \"b\"",
            "1 [0] \"c\""
        ]);
    }

    [Fact]
    public async Task ExecuteBatchBufferedAsync_Should_ReleaseResponseDocument_When_ResultCallbackThrows()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        var seen = new List<SourceSchemaResult>();
        var response = """{"data":{"_0_field":"a","_1_field":"b","_2_field":"c"}}"""u8.ToArray();
        var graphQLClient = new DefaultGraphQLHttpClient(
            new HttpClient(new StaticResponseHandler(() => new MemoryStream(response), "application/json")),
            disposeInnerClient: true);
        await using var client = new HttpSourceSchemaClient(
            graphQLClient,
            new HttpSourceSchemaClientConfiguration(
                "A",
                new Uri("http://localhost:5000/graphql"),
                capabilities: SourceSchemaClientCapabilities.AliasBatching,
                onSourceSchemaResult: (_, _, result) =>
                {
                    seen.Add(result);

                    if (seen.Count == 2)
                    {
                        throw new InvalidOperationException("The callback failed.");
                    }
                }));
        var context = fixture.CreateContext();
        var requests = ImmutableArray.Create(
            CreateRequest(fixture.RootNode, variableCount: 2, lookupTypeName: "Query"),
            CreateRequest(fixture.RootNode, variableCount: 1, lookupTypeName: "Query"));

        // act
        var received = await ExecuteBatchBufferedAsync(client, context, requests);

        // assert
        // The document is released once the result of the failed callback is freed as well.
        received.MatchInlineSnapshots(
        [
            "0 [0] \"a\"",
            "InvalidOperationException: The callback failed."
        ]);
        Assert.IsType<ObjectDisposedException>(Record.Exception(() => seen[1].Data));
    }

    [Fact]
    public async Task ExecuteBatchBufferedAsync_Should_SendRequestOnItsOwn_When_RequestCannotJoinAliasBatch()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateSequenceClient(
            SourceSchemaClientCapabilities.AliasBatching,
            """{"data":{"_0_field":"a","_1_field":"b"}}""",
            """{"data":{"field":"c"}}""");
        var context = fixture.CreateContext();
        var requests = ImmutableArray.Create(
            CreateRequest(fixture.RootNode, variableCount: 1, lookupTypeName: "Query"),
            CreateRequest(fixture.RootNode, variableCount: 0),
            CreateRequest(fixture.RootNode, variableCount: 1, lookupTypeName: "Query"));

        // act
        var streamed = await ExecuteBatchStreamedAsync(client, context, requests);
        var buffered = await ExecuteBatchBufferedAsync(client, context, requests);

        // assert
        Assert.Equal(streamed, buffered);
        buffered.MatchInlineSnapshots(
        [
            "0 [0] \"a\"",
            "2 [0] \"b\"",
            """1 root {"field":"c"}"""
        ]);
    }

    [Fact]
    public async Task CanExecuteBuffered_Should_ReturnFalse_When_RequestNeedsIteratorPath()
    {
        // arrange
        // act
        var result = new
        {
            Query = HttpSourceSchemaClient.CanExecuteBuffered(OperationType.Query, requiresFileUpload: false),
            Subscription = HttpSourceSchemaClient.CanExecuteBuffered(
                OperationType.Subscription,
                requiresFileUpload: false),
            FileUpload = HttpSourceSchemaClient.CanExecuteBuffered(OperationType.Query, requiresFileUpload: true)
        };

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "Query": true,
              "Subscription": false,
              "FileUpload": false
            }
            """);
    }

    [Fact]
    public async Task CanExecuteBatchBuffered_Should_ReturnFalse_When_BatchNeedsIteratorPath()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var defaultClient = CreateClient(SourceSchemaClientCapabilities.Default, "application/json");
        await using var singleRequestClient = CreateClient(SourceSchemaClientCapabilities.None, "application/json");
        await using var aliasClient = CreateClient(SourceSchemaClientCapabilities.AliasBatching, "application/json");
        var query = CreateRequest(fixture.RootNode, variableCount: 0);

        // act
        var result = new
        {
            Query = defaultClient.CanExecuteBatchBuffered([query, query]),
            Subscription = defaultClient.CanExecuteBatchBuffered(
                [query, query with { OperationType = OperationType.Subscription }]),
            FileUpload = defaultClient.CanExecuteBatchBuffered(
                [query with { RequiresFileUpload = true }, query with { RequiresFileUpload = true }]),
            SingleRequests = singleRequestClient.CanExecuteBatchBuffered([query, query]),
            AliasBatchedOperations = aliasClient.CanExecuteBatchBuffered([query, query]),
            AliasBatchedSubscription = aliasClient.CanExecuteBatchBuffered(
                [query, query with { OperationType = OperationType.Subscription }])
        };

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "Query": true,
              "Subscription": false,
              "FileUpload": false,
              "SingleRequests": false,
              "AliasBatchedOperations": true,
              "AliasBatchedSubscription": false
            }
            """);
    }

    private static HttpSourceSchemaClient CreateClient(
        SourceSchemaClientCapabilities capabilities,
        string contentType,
        params string[] documents)
        => CreateClient(
            capabilities,
            () => new MemoryStream(
                contentType == JsonLines
                    ? CreateJsonLines(documents)
                    : Encoding.UTF8.GetBytes(string.Concat(documents))),
            contentType);

    private static HttpSourceSchemaClient CreateClient(
        SourceSchemaClientCapabilities capabilities,
        Func<Stream> createContent,
        string contentType)
    {
        var graphQLClient = new DefaultGraphQLHttpClient(
            new HttpClient(new StaticResponseHandler(createContent, contentType)),
            disposeInnerClient: true);

        return new HttpSourceSchemaClient(
            graphQLClient,
            new HttpSourceSchemaClientConfiguration(
                "A",
                new Uri("http://localhost:5000/graphql"),
                capabilities: capabilities));
    }

    private static HttpSourceSchemaClient CreateSequenceClient(
        SourceSchemaClientCapabilities capabilities,
        params string[] documents)
    {
        var next = 0;

        return CreateClient(
            capabilities,
            () => new MemoryStream(Encoding.UTF8.GetBytes(documents[next++ % documents.Length])),
            "application/json");
    }

    private static string[] CreateVariableIndexDocuments(int[] variableIndexes)
        => variableIndexes
            .Select(i => $"{{\"variableIndex\":{i},\"data\":{{\"field\":\"{i}\"}}}}")
            .ToArray();

    private static byte[] CreateJsonLines(params string[] documents)
    {
        var builder = new StringBuilder();

        foreach (var document in documents)
        {
            builder.Append(document);
            builder.Append('\n');
        }

        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    private static SourceSchemaClientRequest CreateRequest(
        ExecutionNode node,
        int variableCount,
        string? lookupTypeName = null)
    {
        var sourceText = "query { field }"u8.ToArray();
        var variables = ImmutableArray.CreateBuilder<VariableValues>(variableCount);

        for (var i = 0; i < variableCount; i++)
        {
            variables.Add(new VariableValues(new CompactPath([1, ~i]), JsonSegment.Empty));
        }

        return new SourceSchemaClientRequest
        {
            Node = node,
            SchemaName = "A",
            OperationType = OperationType.Query,
            OperationSourceText = new OperationSourceText(
                "Op",
                OperationType.Query,
                sourceText,
                OperationSourceTextHash.Compute(sourceText)),
            OperationDocument = Utf8GraphQLOperationParser.Parse(sourceText),
            Variables = variables.MoveToImmutable(),
            LookupTypeName = lookupTypeName
        };
    }

    private static SourceSchemaClientRequest CreateUploadRequest(
        ExecutionNode node,
        ChunkedArrayWriter memory,
        int variableCount)
    {
        var request = CreateRequest(node, variableCount);
        var variables = ImmutableArray.CreateBuilder<VariableValues>(variableCount);

        foreach (var variable in request.Variables)
        {
            var start = memory.Position;
            "{}"u8.CopyTo(memory.GetSpan(2));
            memory.Advance(2);
            var values = JsonSegment.Create(memory.GetSequence(start, memory.Position - start));
            variables.Add(variable with { Values = values });
        }

        return request with { RequiresFileUpload = true, Variables = variables.MoveToImmutable() };
    }

    private static async Task<List<string>> ExecuteStreamedAsync(
        HttpSourceSchemaClient client,
        OperationPlanContext context,
        SourceSchemaClientRequest request)
    {
        var sink = new RecordingSink();

        try
        {
            await foreach (var result in client.ExecuteAsync(context, request, TestContext.Current.CancellationToken))
            {
                sink.OnResult(0, result);
            }
        }
        catch (Exception exception)
        {
            sink.OnException(exception);
        }

        return sink.FormatAndDispose();
    }

    private static async Task<List<string>> ExecuteBufferedAsync(
        HttpSourceSchemaClient client,
        OperationPlanContext context,
        SourceSchemaClientRequest request)
    {
        var sink = new RecordingSink();

        try
        {
            await client.ExecuteBufferedAsync(context, request, sink, TestContext.Current.CancellationToken);
        }
        catch (Exception exception)
        {
            sink.OnException(exception);
        }

        return sink.FormatAndDispose();
    }

    private static async Task<List<string>> ExecuteBatchStreamedAsync(
        HttpSourceSchemaClient client,
        OperationPlanContext context,
        ImmutableArray<SourceSchemaClientRequest> requests)
    {
        var sink = new RecordingSink();

        try
        {
            await foreach (var batchResult in client.ExecuteBatchAsync(
                context,
                requests,
                TestContext.Current.CancellationToken))
            {
                sink.OnResult(batchResult.RequestIndex, batchResult.Result);
            }
        }
        catch (Exception exception)
        {
            sink.OnException(exception);
        }

        return sink.FormatAndDispose();
    }

    private static async Task<List<string>> ExecuteBatchBufferedAsync(
        HttpSourceSchemaClient client,
        OperationPlanContext context,
        ImmutableArray<SourceSchemaClientRequest> requests)
    {
        var sink = new RecordingSink();

        try
        {
            await client.ExecuteBatchBufferedAsync(context, requests, sink, TestContext.Current.CancellationToken);
        }
        catch (Exception exception)
        {
            sink.OnException(exception);
        }

        return sink.FormatAndDispose();
    }

    private sealed class RecordingSink(int stopAfter = int.MaxValue) : ISourceSchemaResultSink
    {
        private readonly List<(int RequestIndex, SourceSchemaResult Result)> _results = [];
        private Exception? _exception;

        public bool OnResult(int requestIndex, SourceSchemaResult result)
        {
            _results.Add((requestIndex, result));
            return _results.Count < stopAfter;
        }

        public void OnException(Exception exception) => _exception = exception;

        public List<string> Format()
        {
            var lines = new List<string>();

            foreach (var (requestIndex, result) in _results)
            {
                lines.Add($"{requestIndex} {FormatPath(result.Path)} {FormatData(result)}");
            }

            if (_exception is not null)
            {
                lines.Add($"{_exception.GetType().Name}: {_exception.Message}");
            }

            return lines;
        }

        public List<string> FormatAndDispose()
        {
            var lines = Format();
            DisposeResults();
            return lines;
        }

        public void DisposeResults()
        {
            foreach (var (_, result) in _results)
            {
                result.Dispose();
            }

            _results.Clear();
        }

        private static string FormatPath(CompactPath path)
        {
            if (path.IsRoot)
            {
                return "root";
            }

            var builder = new StringBuilder();

            foreach (var segment in path.Segments)
            {
                builder.Append('[');
                builder.Append(~segment);
                builder.Append(']');
            }

            return builder.ToString();
        }

        private static string FormatData(SourceSchemaResult result)
        {
            if (result.LookupData is { } lookupData)
            {
                return lookupData.GetRawText();
            }

            if (result.Data.ValueKind is JsonValueKind.Object)
            {
                return result.Data.GetRawText();
            }

            return result.Errors is null ? "none" : "errors";
        }
    }

    private sealed class EmptyFileLookup : IFileLookup
    {
        public bool TryGetFile(string name, [NotNullWhen(true)] out IFile? file)
        {
            file = null;
            return false;
        }
    }

    private sealed class StaticResponseHandler(Func<Stream> createContent, string contentType) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var content = new StreamContent(createContent());
            content.Headers.TryAddWithoutValidation("Content-Type", contentType + "; charset=utf-8");

            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class TrackingStream(byte[] content) : MemoryStream(content)
    {
        public bool IsDisposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class FailingStream(byte[] prefix) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
            => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_position == prefix.Length)
            {
                throw new IOException("The connection was reset.");
            }

            var length = Math.Min(buffer.Length, prefix.Length - _position);
            prefix.AsSpan(_position, length).CopyTo(buffer);
            _position += length;
            return length;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(Read(buffer.Span));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => Task.FromResult(Read(buffer.AsSpan(offset, count)));

        public override void Flush() => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
