using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using HotChocolate.Execution;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Types.Relay;

public class GlobalIdInputValueFormatterTests
{
    [Fact]
    public async Task Format_Should_ReportFirst128Characters_When_IdIsInvalid()
    {
        // act
        var result = await ExecuteAsync(
            "query($id: ID!) { bookTitle(id: $id) }",
            "id",
            new string('!', 200));

        // assert
        var error = Assert.Single(result.ExpectQueryResult().Errors);
        Assert.Equal(
            "The ID `" + new string('!', 128) + "...` has an invalid format.",
            error.Message);
    }

    [Fact]
    public async Task Format_Should_ReportFirst128Characters_When_TypeNameDoesNotMatch()
    {
        // arrange
        var id = Convert.ToBase64String(Encoding.UTF8.GetBytes(new string('A', 200) + "\ni1"));

        // act
        var result = await ExecuteAsync(
            "query($id: ID!) { bookTitle(id: $id) }",
            "id",
            id);

        // assert
        var error = Assert.Single(result.ExpectQueryResult().Errors);
        Assert.Equal(
            "The ID `"
                + string.Concat(Enumerable.Repeat("QUFB", 32))
                + "...` is not an ID of `Book`.",
            error.Message);
    }

    [Fact]
    public async Task Format_Should_ReportFirst128Characters_When_IdInListIsInvalid()
    {
        // act
        var result = await ExecuteAsync(
            "query($ids: [ID!]!) { bookTitles(ids: $ids) }",
            "ids",
            new List<object> { "Qm9vawppMQ==", new string('!', 200) });

        // assert
        var error = Assert.Single(result.ExpectQueryResult().Errors);
        Assert.Equal(
            "The IDs `Qm9vawppMQ==, " + new string('!', 114) + "...` have an invalid format.",
            error.Message);
    }

    private static Task<IExecutionResult> ExecuteAsync(
        string query,
        string variableName,
        object variableValue)
        => new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<Query>()
            .AddGlobalObjectIdentification(registerNodeInterface: false)
            .ExecuteRequestAsync(
                QueryRequestBuilder.New()
                    .SetQuery(query)
                    .SetVariableValue(variableName, variableValue)
                    .Create());

    public class Query
    {
        public string GetBookTitle([ID("Book")] int id) => "Book";

        public string GetBookTitles([ID("Book")] int[] ids) => "Book";
    }
}
