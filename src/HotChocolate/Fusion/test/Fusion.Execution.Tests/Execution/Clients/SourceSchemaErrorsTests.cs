using HotChocolate.Buffers;
using HotChocolate.Fusion.Text.Json;

namespace HotChocolate.Fusion.Execution.Clients;

public sealed class SourceSchemaErrorsTests
{
    [Fact]
    public void FindFirstReportedError_Should_PreferEarlierChild_When_ParentHasALaterError()
    {
        // arrange
        using var arena = new MemoryArena();
        var payload = """
            [
              {"message":"unrelated","path":["viewer"]},
              {"message":"first","path":["product","name"]},
              {"message":"second","path":["product"]},
              {"message":"third","path":["product","name"]}
            ]
            """u8.ToArray();
        using var document = SourceResultDocument.Parse(arena, payload, payload.Length);
        var errors = SourceSchemaErrors.From(document.Root)!;
        var product = errors.Trie["product"];

        // act
        var error = product.FindFirstReportedError();

        // assert
        Assert.Equal("first", error?.Message);
        Assert.Equal("second", product.Error?.Message);
        Assert.Equal("first", product["name"].Error?.Message);
    }
}
