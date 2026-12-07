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
                    "Expected a `RightBrace`-token, but found a `EndOfFile`-token.",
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

    [Fact]
    public void Generate_Should_ReportFieldConflicts_When_CovariantMergingDisabled()
    {
        Assert.Collection(
            AssertError(
                Path.Combine("__resources__", "CovariantFieldsQuery.graphql"),
                Path.Combine("__resources__", "CovariantFieldsSchema.graphql"),
                Path.Combine("__resources__", "Schema.extensions.graphql")),
            error =>
            {
                Assert.Equal("SS0002", error.Code);
                Assert.Equal(
                    "Fields `countryCode` conflict because they return conflicting types "
                    + "`String!` and `String`. Use different aliases on the fields to fetch "
                    + "both if this was intentional.",
                    error.Message);
            },
            error =>
            {
                Assert.Equal("SS0002", error.Code);
                Assert.Equal(
                    "Fields `countryCode` conflict because they return conflicting types "
                    + "`String` and `String!`. Use different aliases on the fields to fetch "
                    + "both if this was intentional.",
                    error.Message);
            });
    }

    [Fact]
    public void Generate_Should_AcceptCovariantFields_When_CovariantMergingEnabled()
    {
        // arrange
        var settings = new CSharpGeneratorSettings { EnableCovariantFieldMerging = true };

        // act
        var result = CSharpGenerator.Generate(
            [
                Path.Combine("__resources__", "CovariantFieldsQuery.graphql"),
                Path.Combine("__resources__", "CovariantFieldsSchema.graphql"),
                Path.Combine("__resources__", "Schema.extensions.graphql")
            ],
            settings);

        // assert
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Generate_Should_ReturnNoErrors_When_OperationsShareLargeFragment()
    {
        // arrange
        var directory = Directory.CreateTempSubdirectory();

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
            var result = CSharpGenerator.Generate(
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
}
