using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace HotChocolate.Transport.Http;

public class GraphQLHttpResponseReadTimeoutTests
{
    private const string EventStream = "text/event-stream";
    private const string JsonLines = "application/jsonl";
    private const string SseKeepAlive = ":\n\n";
    private const string JsonLinesKeepAlive = " \n";
    private const string TimeoutMessage =
        "No data (including keep-alive messages) was received on the response stream "
        + "within the configured read timeout of 0.5 seconds.";

    [Fact]
    public async Task ReadAsResultStream_Should_ThrowTimeoutException_When_SseStreamGoesSilent()
    {
        // arrange
        using var response = CreateResponse(EventStream, new ScriptedStream([SseKeepAlive]));

        // act
        var exception = await Assert.ThrowsAsync<TimeoutException>(
            () => ReadDataAsync(response, TimeSpan.FromMilliseconds(500)));

        // assert
        Assert.Equal(TimeoutMessage, exception.Message);
    }

    [Fact]
    public async Task ReadAsResultStream_Should_ReturnResults_When_SseKeepAlivesArriveWithinTimeout()
    {
        // arrange
        // the keep-alives span three timeout windows before the result arrives
        var chunks = Enumerable.Repeat(SseKeepAlive, 15)
            .Append("event: next\ndata: {\"data\":{\"a\":1}}\n\n")
            .Append("event: complete\n\n");
        using var response = CreateResponse(
            EventStream,
            new ScriptedStream(chunks, TimeSpan.FromMilliseconds(100), stallAtEnd: false));

        // act
        var results = await ReadDataAsync(response, TimeSpan.FromMilliseconds(500));

        // assert
        Assert.Equal(["""{"a":1}"""], results);
    }

    [Fact]
    public async Task ReadAsResultStream_Should_ThrowTimeoutException_When_JsonLinesStreamGoesSilent()
    {
        // arrange
        using var response = CreateResponse(
            JsonLines,
            new ScriptedStream(["""{"data":{"a":1}}""" + "\n", JsonLinesKeepAlive]));

        // act
        var exception = await Assert.ThrowsAsync<TimeoutException>(
            () => ReadDataAsync(response, TimeSpan.FromMilliseconds(500)));

        // assert
        Assert.Equal(TimeoutMessage, exception.Message);
    }

    [Fact]
    public async Task ReadAsResultStream_Should_ReturnResults_When_JsonLinesKeepAlivesArriveWithinTimeout()
    {
        // arrange
        // the keep-alives span three timeout windows before the result arrives
        var chunks = Enumerable.Repeat(JsonLinesKeepAlive, 15)
            .Append("""{"data":{"a":1}}""" + "\n");
        using var response = CreateResponse(
            JsonLines,
            new ScriptedStream(chunks, TimeSpan.FromMilliseconds(100), stallAtEnd: false));

        // act
        var results = await ReadDataAsync(response, TimeSpan.FromMilliseconds(500));

        // assert
        Assert.Equal(["""{"a":1}"""], results);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void ReadAsResultStream_Should_ThrowArgumentOutOfRangeException_When_TimeoutIsInvalid(
        int milliseconds)
    {
        // arrange
        using var response = CreateResponse(EventStream, new ScriptedStream([]));

        // act
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => response.ReadAsResultStreamAsync(TimeSpan.FromMilliseconds(milliseconds)));

        // assert
        Assert.Equal("readTimeout", exception.ParamName);
    }

    private static GraphQLHttpResponse CreateResponse(string contentType, Stream body)
    {
        var message = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(body)
        };
        message.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return new GraphQLHttpResponse(message);
    }

    private static async Task<List<string>> ReadDataAsync(GraphQLHttpResponse response, TimeSpan readTimeout)
    {
        var results = new List<string>();

        await foreach (var result in response
            .ReadAsResultStreamAsync(readTimeout)
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            using (result)
            {
                results.Add(result.Data.GetRawText());
            }
        }

        return results;
    }

    /// <summary>
    /// Returns the given chunks one read at a time, each after the given delay, and then either
    /// ends or stalls until the read is canceled.
    /// </summary>
    private sealed class ScriptedStream(
        IEnumerable<string> chunks,
        TimeSpan delay = default,
        bool stallAtEnd = true)
        : Stream
    {
        private readonly Queue<byte[]> _chunks = new(chunks.Select(Encoding.UTF8.GetBytes));
        private byte[]? _current;
        private int _offset;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            if (_current is null)
            {
                if (!_chunks.TryDequeue(out _current))
                {
                    if (stallAtEnd)
                    {
                        await Task.Delay(Timeout.Infinite, cancellationToken);
                    }

                    return 0;
                }

                _offset = 0;

                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, cancellationToken);
                }
            }

            if (buffer.Length == 0)
            {
                return 0;
            }

            var length = Math.Min(buffer.Length, _current.Length - _offset);
            _current.AsMemory(_offset, length).CopyTo(buffer);
            _offset += length;

            if (_offset == _current.Length)
            {
                _current = null;
            }

            return length;
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush() => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
