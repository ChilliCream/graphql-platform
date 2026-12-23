using System.Text;
using System.Text.Json;

namespace HotChocolate.Transport.Http.Tests;

public sealed class OperationRequestTests
{
    [Fact]
    public async Task Should_WriteNullValues()
    {
        // arrange
        var request = new OperationRequest(
            null,
            "abc",
            "myOperation",
            variables: new Dictionary<string, object?>
            {
                ["abc"] = "def",
                ["hij"] = null
            });

        await using var memory = new MemoryStream();
        await using var writer = new Utf8JsonWriter(memory);

        // act
        request.WriteTo(writer);
        await writer.FlushAsync(TestContext.Current.CancellationToken);

        // assert
        var result = Encoding.UTF8.GetString(memory.ToArray());
        Assert.Equal(
            """{"id":"abc","operationName":"myOperation","variables":{"abc":"def","hij":null}}""",
            result);
    }

    [Fact]
    public async Task Should_WriteSByteVariableAsNumber()
    {
        // arrange
        var request = new OperationRequest(
            null,
            "abc",
            "myOperation",
            variables: new Dictionary<string, object?>
            {
                ["value"] = (sbyte)2
            });

        await using var memory = new MemoryStream();
        await using var writer = new Utf8JsonWriter(memory);

        // act
        request.WriteTo(writer);
        await writer.FlushAsync(TestContext.Current.CancellationToken);

        // assert
        var result = Encoding.UTF8.GetString(memory.ToArray());
        Assert.Equal(
            """{"id":"abc","operationName":"myOperation","variables":{"value":2}}""",
            result);
    }
}
