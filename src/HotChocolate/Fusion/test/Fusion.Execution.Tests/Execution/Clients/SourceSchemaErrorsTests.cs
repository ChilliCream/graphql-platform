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
        Assert.Same(product.Error, product.FindFieldError());
        Assert.Equal("first", product["name"].Error?.Message);
    }

    [Fact]
    public void FindFirstReportedError_Should_UseFirstFieldError_When_EmptyPathComesFirst()
    {
        // arrange
        using var arena = new MemoryArena();
        var payload = """
            [
              {"message":"empty","path":[]},
              {"message":"first","path":["items",1,"name"]},
              {"message":"second","path":["items",0,"name"]}
            ]
            """u8.ToArray();
        using var document = SourceResultDocument.Parse(arena, payload, payload.Length);
        var errors = SourceSchemaErrors.From(document.Root)!;

        // act
        var error = errors.Trie.FindFirstReportedError();

        // assert
        Assert.Equal("first", error?.Message);
    }
}
