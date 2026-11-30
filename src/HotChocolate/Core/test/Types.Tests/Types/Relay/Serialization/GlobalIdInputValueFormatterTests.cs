using System.Text;
using HotChocolate.Execution;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Types.Relay;

public class GlobalIdInputValueFormatterTests
{
    [Fact]
    public async Task Format_Should_ReportFirst128TypeNameCharacters_When_TypeNameDoesNotMatch()
    {
        // arrange
        var id = Convert.ToBase64String(Encoding.UTF8.GetBytes(new string('A', 200) + ":1"));

        // act
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .AddGlobalObjectIdentification(registerNodeInterface: false)
                .ExecuteRequestAsync(
                    OperationRequestBuilder.New()
                        .SetDocument("query($id: ID!) { bookTitle(id: $id) }")
                        .SetVariableValues(new Dictionary<string, object?> { ["id"] = id })
                        .Build(),
                    cancellationToken: TestContext.Current.CancellationToken);

        // assert
        var error = Assert.Single(result.ExpectOperationResult().Errors);
        Assert.Equal(
            "The node id type name `"
                + new string('A', 128)
                + "...` does not match the expected type name `Book`.",
            error.Message);
    }

    public class Query
    {
        public string GetBookTitle([ID("Book")] int id) => "Book";
    }
}
