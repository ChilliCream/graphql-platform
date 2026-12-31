using System.Text;
using HotChocolate.Buffers;
using HotChocolate.Fusion.Text.Json;

namespace HotChocolate.Fusion.Execution.Clients;

public sealed class SourceSchemaErrorsTests
{
    [Fact]
    public void CreateRequestErrors_Should_KeepMessageAndExtensions_When_ErrorHasPathAndLocations()
    {
        // arrange
        using var arena = new MemoryArena();
        using var document = Parse(
            arena,
            """
            [
              {
                "message": "Subscribe rejected",
                "path": ["onFail"],
                "locations": [{ "line": 1, "column": 16 }],
                "extensions": { "code": "REJECTED", "retryable": true }
              }
            ]
            """);

        // act
        var errors = SourceSchemaErrors.CreateRequestErrors(document.Root);

        // assert
        errors.MatchInlineSnapshot(
            """
            "errors": [
              {
                "message": "Subscribe rejected",
                "extensions": {
                  "code": "REJECTED",
                  "retryable": true
                }
              }
            ]
            """);
    }

    [Fact]
    public void CreateRequestErrors_Should_SkipEntries_When_EntryHasNoMessage()
    {
        // arrange
        using var arena = new MemoryArena();
        using var document = Parse(
            arena,
            """[{ "extensions": { "code": "NO_MESSAGE" } }, "text", { "message": "Kept" }]""");

        // act
        var errors = SourceSchemaErrors.CreateRequestErrors(document.Root);

        // assert
        var error = Assert.Single(errors);
        Assert.Equal("Kept", error.Message);
    }

    [Fact]
    public void CreateRequestErrors_Should_ReturnEmpty_When_ErrorsIsNotAnArray()
    {
        // arrange
        using var arena = new MemoryArena();
        using var document = Parse(arena, """{ "message": "Not an array" }""");

        // act
        var errors = SourceSchemaErrors.CreateRequestErrors(document.Root);

        // assert
        Assert.Empty(errors);
    }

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

    private static SourceResultDocument Parse(IMemoryArena arena, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);

        return SourceResultDocument.Parse(arena, bytes, bytes.Length);
    }
}
