using System.Linq;
using System.Threading.Tasks;
using HotChocolate.Execution;
using HotChocolate.Types.Relay;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Data.Filters;

public class FilterGlobalIdInputValueFormatterTests
{
    [Fact]
    public async Task Format_Should_ReportFirst128Characters_When_IdIsInvalid()
    {
        // arrange
        var executor = await CreateExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            $$"""
            {
              books(where: { id: { eq: "{{new string('!', 200)}}" } }) {
                id
              }
            }
            """);

        // assert
        var error = Assert.Single(result.ExpectQueryResult().Errors!);
        Assert.Equal(
            "The ID `" + new string('!', 128) + "...` has an invalid format.",
            error.Message);
    }

    [Fact]
    public async Task Format_Should_ReportFirst128Characters_When_IdInListIsInvalid()
    {
        // arrange
        var executor = await CreateExecutorAsync();
        var id = new IdSerializer().Serialize("Book", "a");

        // act
        var result = await executor.ExecuteAsync(
            $$"""
            {
              books(where: { id: { in: ["{{id}}", "{{new string('!', 200)}}"] } }) {
                id
              }
            }
            """);

        // assert
        var error = Assert.Single(result.ExpectQueryResult().Errors!);
        Assert.Equal(
            "The IDs `Qm9vawpkYQ==, " + new string('!', 114) + "...` have an invalid format.",
            error.Message);
    }

    private static ValueTask<IRequestExecutor> CreateExecutorAsync()
        => new ServiceCollection()
            .AddGraphQL()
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
