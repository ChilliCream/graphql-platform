using HotChocolate.Execution;
using HotChocolate.Execution.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.HotChocolate.Tests;

/// <summary>
/// Creates a GraphQL server from source text that both generators complete.
/// </summary>
internal static class TestSchema
{
    public static Task<IRequestExecutor> CreateExecutorAsync(params string[] sources)
        => CreateExecutorAsync(static _ => { }, sources);

    public static async Task<IRequestExecutor> CreateExecutorAsync(
        Action<IRequestExecutorBuilder> configure,
        params string[] sources)
    {
        var code = GeneratedCode.Create(sources);
        var services = new ServiceCollection();
        services.AddFoam();
        var builder = services.AddGraphQL();
        configure(builder);
        code.AddTypes(builder, "BoardTypes");
        return await builder.BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);
    }
}
