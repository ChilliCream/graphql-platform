using CookieCrumble;
using HotChocolate.Execution;
using HotChocolate.Types.Relay;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Data.Filters;

public class FilterGlobalIdInputValueFormatterTests
{
    [Fact]
    public async Task Format_Should_ReportNodeIdFormatError_When_IdIsInvalid()
    {
        // arrange
        var executor = await CreateExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            """
            {
              books(where: { id: { eq: "book" } }) {
                id
              }
            }
            """);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The node ID string has an invalid format.",
                  "locations": [
                    {
                      "line": 2,
                      "column": 3
                    }
                  ],
                  "path": [
                    "books"
                  ],
                  "extensions": {
                    "originalValue": "book"
                  }
                }
              ],
              "data": null
            }
            """);
    }

    [Fact]
    public async Task Format_Should_ReportInvalidId_When_IdInListIsInvalid()
    {
        // arrange
        var executor = await CreateExecutorAsync();
        var id = executor.Schema.Services
            .GetRequiredService<INodeIdSerializer>()
            .Format("Book", "a");

        // act
        var result = await executor.ExecuteAsync(
            $$"""
            {
              books(where: { id: { in: ["{{id}}", "book"] } }) {
                id
              }
            }
            """);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The node ID string has an invalid format.",
                  "locations": [
                    {
                      "line": 2,
                      "column": 3
                    }
                  ],
                  "path": [
                    "books"
                  ],
                  "extensions": {
                    "originalValue": "book"
                  }
                }
              ],
              "data": null
            }
            """);
    }

    private static ValueTask<IRequestExecutor> CreateExecutorAsync()
        => new ServiceCollection()
            .AddGraphQL()
            .AddLegacyNodeIdSerializer()
            .AddGlobalObjectIdentification(registerNodeInterface: false)
            .AddFiltering()
            .AddQueryType<Query>()
            .BuildRequestExecutorAsync();

    public class Query
    {
        [UseFiltering]
        public IQueryable<Book> GetBooks() => new[] { new Book { Id = "a" } }.AsQueryable();
    }

    public class Book
    {
        [ID]
        public string Id { get; set; } = default!;
    }
}
