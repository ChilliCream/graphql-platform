using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using HotChocolate.Types;
using HotChocolate.Execution;
using HotChocolate.Language;
using IO = System.IO;

namespace HotChocolate.PersistedOperations.FileSystem;

public class IntegrationTests
{
    [Fact]
    public async Task ExecutePersistedOperation()
    {
        // arrange
        var documentId = Guid.NewGuid().ToString("N");
        var cacheDirectory = IO.Path.GetTempPath();
        var cachedOperation = IO.Path.Combine(cacheDirectory, documentId + ".graphql");

        await File.WriteAllTextAsync(cachedOperation, "{ __typename }", TestContext.Current.CancellationToken);

        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType(c => c.Name("Query").Field("a").Resolve("b"))
                .AddFileSystemOperationDocumentStorage(cacheDirectory)
                .UseRequest((_, n) => async c =>
                {
                    await n(c);

                    if (c.IsPersistedOperationDocument())
                    {
                        var result = c.Result.ExpectOperationResult();
                        result.Extensions = result.Extensions.SetItem("persistedDocument", true);
                    }
                })
                .UsePersistedOperationPipeline()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        try
        {
            // act
            var result = await executor.ExecuteAsync(
                OperationRequest.FromId(documentId),
                TestContext.Current.CancellationToken);

            // assert
            result.MatchSnapshot();
        }
        finally
        {
            File.Delete(cachedOperation);
        }
    }

    [Fact]
    public async Task ExecutePersistedOperation_NotFound()
    {
        // arrange
        var documentId = Guid.NewGuid().ToString("N");
        var cacheDirectory = IO.Path.GetTempPath();
        var cachedOperation = IO.Path.Combine(cacheDirectory, documentId + ".graphql");

        await File.WriteAllTextAsync(cachedOperation, "{ __typename }", TestContext.Current.CancellationToken);

        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType(c => c.Name("Query").Field("a").Resolve("b"))
                .AddFileSystemOperationDocumentStorage(cacheDirectory)
                .UseRequest((_, n) => async c =>
                {
                    await n(c);

                    if (c.IsPersistedOperationDocument())
                    {
                        var result = c.Result.ExpectOperationResult();
                        result.Extensions = result.Extensions.SetItem("persistedDocument", true);
                    }
                })
                .UsePersistedOperationPipeline()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        try
        {
            // act
            var result = await executor.ExecuteAsync(
                OperationRequest.FromId("does_not_exist"),
                TestContext.Current.CancellationToken);

            // assert
            result.MatchSnapshot();
        }
        finally
        {
            File.Delete(cachedOperation);
        }
    }

    [Fact]
    public async Task ExecutePersistedOperation_Should_Succeed_When_Fields_Exceed_Request_Parser_Limit()
    {
        // arrange
        // 2100 aliased fields exceed the request parser limit of 2048
        var documentId = Guid.NewGuid().ToString("N");
        var cacheDirectory = IO.Path.GetTempPath();
        var cachedOperation = IO.Path.Combine(cacheDirectory, documentId + ".graphql");

        const int fieldCount = 2_100;
        var sb = new StringBuilder();
        sb.Append('{');

        for (var i = 0; i < fieldCount; i++)
        {
            sb.Append($" a{i}: a");
        }

        sb.Append(" }");

        await File.WriteAllTextAsync(cachedOperation, sb.ToString(), TestContext.Current.CancellationToken);

        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType(c => c.Name("Query").Field("a").Resolve("b"))
                .AddFileSystemOperationDocumentStorage(cacheDirectory)
                .UsePersistedOperationPipeline()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        try
        {
            // act
            var result = await executor.ExecuteAsync(
                OperationRequest.FromId(documentId),
                TestContext.Current.CancellationToken);

            // assert
            using var json = JsonDocument.Parse(result.ToJson());
            Assert.False(json.RootElement.TryGetProperty("errors", out _));
            Assert.Equal(fieldCount, json.RootElement.GetProperty("data").EnumerateObject().Count());
        }
        finally
        {
            File.Delete(cachedOperation);
        }
    }

    [Fact]
    public async Task ExecuteAutomaticPersistedOperation_NotFound_Returns_A_New_Result_Per_Request()
    {
        // arrange
        var cacheDirectory = IO.Path.Combine(IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(cacheDirectory);

        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType(c => c.Name("Query").Field("a").Resolve("b"))
                .AddFileSystemOperationDocumentStorage(cacheDirectory)
                .UseAutomaticPersistedOperationPipeline()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        try
        {
            // act
            var first = await executor.ExecuteAsync(
                OperationRequest.FromId("does_not_exist"),
                TestContext.Current.CancellationToken);
            await first.DisposeAsync();

            var second = await executor.ExecuteAsync(
                OperationRequest.FromId("does_not_exist"),
                TestContext.Current.CancellationToken);

            // assert
            // results own request resources (memory, cleanup tasks) and are disposed by the transport,
            // so they must never be shared between requests.
            Assert.NotSame(first, second);
            var error = Assert.Single(second.ExpectOperationResult().Errors);
            Assert.Equal("PersistedQueryNotFound", error.Message);
            Assert.Equal(400, second.ContextData[ExecutionContextData.HttpStatusCode]);
            await second.DisposeAsync();
        }
        finally
        {
            Directory.Delete(cacheDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task ExecuteAutomaticPersistedOperation()
    {
        // arrange
        var cacheDirectory = IO.Path.GetTempPath();
        const string documentHash = "hash";

        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType(c => c.Name("Query").Field("a").Resolve("b"))
                .AddFileSystemOperationDocumentStorage(cacheDirectory)
                .UseRequest((_, n) => async c =>
                {
                    await n(c);

                    if (c.IsPersistedOperationDocument())
                    {
                        var result = c.Result.ExpectOperationResult();
                        result.Extensions = result.Extensions.SetItem("persistedDocument", true);
                    }
                })
                .UseAutomaticPersistedOperationPipeline()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        try
        {
            // act
            var result = await executor.ExecuteAsync(
                OperationRequestBuilder.New()
                    .SetDocumentId(documentHash)
                    .SetDocument(Utf8GraphQLParser.Parse("{ __typename }"))
                    .SetDocumentHash(new OperationDocumentHash(documentHash, "MD5", HashFormat.Base64))
                    .SetExtensions(new Dictionary<string, object?>
                    {
                        {
                            "persistedQuery",
                            new Dictionary<string, object?>
                            {
                                { "version", 1 },
                                { "md5Hash", documentHash }
                            }
                        }
                    })
                    .Build(),
                TestContext.Current.CancellationToken);

            // assert
            result.MatchSnapshot();
        }
        finally
        {
            File.Delete(IO.Path.Combine(cacheDirectory, documentHash + ".graphql"));
        }
    }
}
