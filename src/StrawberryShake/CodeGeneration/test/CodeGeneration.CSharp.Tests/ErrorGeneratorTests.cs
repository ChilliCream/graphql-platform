using System.IO;
using ChilliCream.Testing;
using Xunit;
using static StrawberryShake.CodeGeneration.CSharp.GeneratorTestHelper;

namespace StrawberryShake.CodeGeneration.CSharp;

public class ErrorGeneratorTests
{
    [Fact]
    public void Generate_NoErrors()
    {
        AssertResult(
            FileResource.Open("Query.graphql"),
            FileResource.Open("Schema.extensions.graphql"),
            FileResource.Open("Schema.graphql"));
    }

    [Fact]
    public void Generate_SyntaxError()
    {
        Assert.Collection(
            AssertError(
                Path.Combine("__resources__", "Query_SyntaxError.graphql"),
                Path.Combine("__resources__", "Schema.extensions.graphql"),
                Path.Combine("__resources__", "Schema.graphql")),
            error =>
            {
                Assert.Equal("SS0001", error.Code);
                Assert.Equal(
                    "Expected a `Name`-token, but found a `EndOfFile`-token.",
                    error.Message);
            });
    }

    [Fact]
    public void Generate_SchemaValidationError()
    {
        Assert.Collection(
            AssertError(
                Path.Combine("__resources__", "Query_SchemaValidationError.graphql"),
                Path.Combine("__resources__", "Schema.extensions.graphql"),
                Path.Combine("__resources__", "Schema.graphql")),
            error =>
            {
                Assert.Equal("SS0002", error.Code);
                Assert.Equal(
                    "The field `someNotExistingField` does not exist on the type `Character`.",
                    error.Message);
            });
    }

    [Fact]
    public void Generate_ChatClient_InvalidNullCheck()
    {
        AssertResult(
            FileResource.Open("ChatMeFiendsNodes.graphql"),
            FileResource.Open("Schema.extensions.graphql"),
            FileResource.Open("ChatSchema.graphql"));
    }

    [Fact]
    public async Task Generate_Should_ReturnNoErrors_When_OperationsShareLargeFragment()
    {
        // arrange
        var directory = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));

        try
        {
            var schemaFile = Path.Combine(directory.FullName, "Schema.graphql");
            var operationsFile = Path.Combine(directory.FullName, "Operations.graphql");
            var values = string.Join(' ', Enumerable.Repeat("0", 4_000));
            File.WriteAllText(schemaFile, "type Query { echo(values: [Int!]): Int }");
            File.WriteAllLines(
                operationsFile,
                Enumerable.Range(0, 30)
                    .Select(i => $"query Q{i} {{ ...F }}")
                    .Append($"fragment F on Query {{ echo(values: [{values}]) }}"));

            // act
            var result = await CSharpGenerator.GenerateAsync(
                [
                    operationsFile,
                    schemaFile,
                    Path.Combine("__resources__", "Schema.extensions.graphql")
                ],
                new CSharpGeneratorSettings());

            // assert
            Assert.Empty(result.Errors);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // TODO : this is a bug with the code generation.
    /*
    [Fact]
    public void ClosePaymentsMutationErrors()
    {
        AssertResult(
            FileResource.Open("PaymentSchema.graphql"),
            FileResource.Open("Schema.extensions.graphql"),
            FileResource.Open("PaymentQuery.graphql"));
    }
    */
}
