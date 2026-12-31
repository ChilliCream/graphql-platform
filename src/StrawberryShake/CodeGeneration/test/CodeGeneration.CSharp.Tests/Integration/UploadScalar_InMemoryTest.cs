using static StrawberryShake.CodeGeneration.CSharp.Integration.UploadScalar.UploadSchemaHelpers;
using HotChocolate.AspNetCore.Tests.Utilities;
using Microsoft.Extensions.DependencyInjection;

namespace StrawberryShake.CodeGeneration.CSharp.Integration.UploadScalar_InMemory;

public sealed class UploadScalarInMemoryTest : ServerTestBase
{
    public UploadScalarInMemoryTest(TestServerFactory serverFactory) : base(serverFactory)
    {
    }

    [Theory]
    [InlineData(null)]
    [InlineData("application/pdf")]
    public async Task Execute_UploadScalar_Argument(string? contentType)
    {
        // arrange
        var client = CreateClient();
        await using var data = CreateStream("a");

        // act
        var result = await client.TestUpload.ExecuteAsync(
            "foo",
            new Upload(data, "test-file", contentType),
            null,
            null,
            null,
            null,
            null,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal($"[test-file:a|{contentType}]", result.Data!.Upload);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("application/pdf")]
    public async Task Execute_UploadScalarList_Argument(string? contentType)
    {
        // arrange
        var client = CreateClient();
        await using var dataA = CreateStream("a");
        await using var dataB = CreateStream("b");

        // act
        var result = await client.TestUpload.ExecuteAsync(
            "foo",
            null,
            new Upload?[] { new Upload(dataA, "A", contentType), new Upload(dataB, "B", contentType) },
            null,
            null,
            null,
            null,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal($"[A:a|{contentType}],[B:b|{contentType}]", result.Data!.Upload);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("application/pdf")]
    public async Task Execute_UploadScalarNested_Argument(string? contentType)
    {
        // arrange
        var client = CreateClient();
        await using var dataA = CreateStream("a");
        await using var dataB = CreateStream("b");

        // act
        var result = await client.TestUpload.ExecuteAsync(
            "foo",
            null,
            null,
            new[] { new Upload?[] { new Upload(dataA, "A", contentType), new Upload(dataB, "B", contentType) } },
            null,
            null,
            null,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal($"[A:a|{contentType}],[B:b|{contentType}]", result.Data!.Upload);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("application/pdf")]
    public async Task Execute_Input_Argument(string? contentType)
    {
        // arrange
        var client = CreateClient();
        await using var data = CreateStream("a");

        // act
        var result = await client.TestUpload.ExecuteAsync(
            "foo",
            null,
            null,
            null,
            new TestInput
            {
                Bar = new BarInput
                {
                    Baz = new BazInput { File = new Upload(data, "test-file", contentType) }
                }
            },
            null,
            null,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal($"[test-file:a|{contentType}]", result.Data!.Upload);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("application/pdf")]
    public async Task Execute_InputList_Argument(string? contentType)
    {
        // arrange
        var client = CreateClient();
        await using var dataA = CreateStream("a");
        await using var dataB = CreateStream("b");
        // act
        var result = await client.TestUpload.ExecuteAsync(
            "foo",
            null,
            null,
            null,
            null,
            new[]
            {
                new TestInput
                {
                    Bar = new BarInput
                    {
                        Baz = new BazInput { File = new Upload(dataA, "A", contentType) }
                    }
                },
                new TestInput
                {
                    Bar = new BarInput
                    {
                        Baz = new BazInput { File = new Upload(dataB, "B", contentType) }
                    }
                }
            },
            null,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal($"[A:a|{contentType}],[B:b|{contentType}]", result.Data!.Upload);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("application/pdf")]
    public async Task Execute_InputNested_Argument(string? contentType)
    {
        // arrange
        var client = CreateClient();
        await using var dataA = CreateStream("a");
        await using var dataB = CreateStream("b");

        // act
        var result = await client.TestUpload.ExecuteAsync(
            "foo",
            null,
            null,
            null,
            null,
            null,
            new[]
            {
                new[]
                {
                    new TestInput
                    {
                        Bar = new BarInput
                        {
                            Baz = new BazInput { File = new Upload(dataA, "A", contentType) }
                        }
                    },
                    new TestInput
                    {
                        Bar = new BarInput
                        {
                            Baz = new BazInput { File = new Upload(dataB, "B", contentType) }
                        }
                    }
                }
            },
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal($"[A:a|{contentType}],[B:b|{contentType}]", result.Data!.Upload);
    }

    public static UploadScalar_InMemoryClient CreateClient()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddUploadScalar_InMemoryClient().ConfigureInMemoryClient();
        var builder = serviceCollection.AddGraphQLServer().AddQueryType();
        Configure(builder);
        IServiceProvider services = serviceCollection.BuildServiceProvider();
        return services.GetRequiredService<UploadScalar_InMemoryClient>();
    }
}
