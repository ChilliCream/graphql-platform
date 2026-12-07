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

    [Fact]
    public async Task Format_Should_ReportTypeNames_When_TypeNameDoesNotMatch()
    {
        // arrange
        var id = Convert.ToBase64String("Author:1"u8);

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
        Assert.Equal("Author", error.Extensions?["typeName"]);
        Assert.Equal("Book", error.Extensions?["expectedTypeName"]);
    }

    [Fact]
    public async Task Format_Should_ThrowNodeIdTypeMismatchException_When_TypeNameDoesNotMatch()
    {
        // arrange
        var schema =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .AddGlobalObjectIdentification(registerNodeInterface: false)
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);
        var formatter = schema.QueryType.Fields["bookTitle"].Arguments["id"].Formatter!;

        // act
        void Action() => formatter.Format(new NodeId("Author", 1));

        // assert
        Assert.Throws<NodeIdTypeMismatchException>(Action);
    }

    public class Query
    {
        public string GetBookTitle([ID("Book")] int id) => "Book";
    }
}
