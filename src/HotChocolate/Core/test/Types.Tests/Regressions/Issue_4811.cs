using System.ComponentModel.DataAnnotations;
using HotChocolate.Execution;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Regressions;

public sealed class Issue_4811
{
    [Fact]
    public async Task Compatible_Constructor_Can_Be_Found_For_Inputs()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .AddMutationType<Mutation>()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchInlineSnapshot(
            """
            schema {
              query: Query
              mutation: Mutation
            }

            type Query {
              book: Book!
            }

            type Mutation {
              addBook(input: CreateCnaeInput!): ADDBookResponse!
            }

            type ADDBookResponse {
              title: String!
            }

            type Book {
              title: String!
            }

            input CNAEMutationInput {
              title: String!
            }

            input CreateCnaeInput {
              cnae: CNAEMutationInput!
            }
            """);
    }

    public class Book
    {
        public string Title { get; set; } = null!;
    }

    public class Query
    {
        public Book GetBook() =>
            new Book
            {
                Title = "C# in depth."
            };
    }

    public class Mutation
    {
        public ADDBookResponse AddBook(CreateCnaeInput input)
        {
            return new ADDBookResponse(input.CNAE.Title);
        }
    }

    public class CreateCnaeInput
    {
        public CreateCnaeInput(CNAEMutationInput cnae)
        {
            CNAE = cnae;
        }

        [Required]
        public CNAEMutationInput CNAE { get; }
    }

    public record CNAEMutationInput(string Title);

    public record ADDBookResponse(string Title);
}
