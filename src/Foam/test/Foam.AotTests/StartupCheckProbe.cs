using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using static Foam.AotTests.Steps;

namespace Foam.AotTests;

internal sealed record ProjectCatalog(int Count);

internal sealed record Note;

internal sealed record Store<TItem>(int Count);

internal sealed record KeyStore(int Count);

internal sealed record KeyScope(int Count);

[Step]
internal sealed partial record CountKeys(bool WithScope)
{
    private IStep<int> Execute() => WithScope ? Flow.Provide(Read(), new KeyScope(2)) : Read();

    private static IStep<int> Read()
        => Flow.Step((KeyStore store, [Scoped] KeyScope? scope) => store.Count + (scope?.Count ?? 0));
}

[Step]
internal sealed partial record CountProjects
{
    private int Execute(ProjectCatalog catalog) => catalog.Count;
}

[Step]
internal sealed partial record CountStored<TItem>
{
    private int Execute(Store<TItem> store) => store.Count;
}

[Step]
internal sealed partial record CountDashboard
{
    private IStep<int> Execute()
        => from projects in CountProjects()
           from notes in CountStored<Note>()
           select projects + notes;
}

internal static class StartupCheckProbe
{
    public static async Task VerifyAsync()
    {
        await RejectTheStartAsync();
        await StartAndRunAsync();
        await StartWithoutTheCheckAsync();
    }

    private static async Task RejectTheStartAsync()
    {
        using var host = CreateHost(static services => services.AddFoam().ValidateOnStart());
        try
        {
            await host.StartAsync();
        }
        catch (InvalidOperationException error) when (Equals(error.Data["foam.code"], "FOAM928"))
        {
            CheckNamed(error, "ProjectCatalog", "CountProjects");
            CheckNamed(error, "Store<Foam.AotTests.Note>", "CountStored<Foam.AotTests.Note>");
            CheckNamed(error, "KeyStore", "CountKeys.Read");
            Console.WriteLine(
                "Startup check without services: FOAM928 names ProjectCatalog, Store<Note>, and KeyStore");
            return;
        }

        throw ThrowHelper.Unexpected("Start without services", "FOAM928", "a started host");
    }

    private static async Task StartAndRunAsync()
    {
        using var host = CreateHost(static services =>
        {
            services.AddFoam().ValidateOnStart();
            services.AddSingleton(new ProjectCatalog(3));
            services.AddSingleton(new Store<Note>(2));
            services.AddSingleton(new KeyStore(7));
        });
        await host.StartAsync();
        await using var scope = host.Services.CreateAsyncScope();
        var executor = scope.ServiceProvider.GetRequiredService<IStepExecutor>();

        var result = await executor.ExecuteAsync(CountDashboard());

        if (result.Value != 5)
        {
            throw ThrowHelper.Unexpected("Step after the startup check", 5, result.Value);
        }

        var keys = await executor.ExecuteAsync(CountKeys(withScope: false));
        var scopedKeys = await executor.ExecuteAsync(CountKeys(withScope: true));
        if ((keys.Value, scopedKeys.Value) != (7, 9))
        {
            throw ThrowHelper.Unexpected("Private step with an optional scope", (7, 9), (keys.Value, scopedKeys.Value));
        }

        Console.WriteLine(
            $"Startup check with services: CountDashboard returned {result.Value} and CountKeys returned "
                + $"{keys.Value} without the scope and {scopedKeys.Value} with it");
        await host.StopAsync();
    }

    private static async Task StartWithoutTheCheckAsync()
    {
        using var host = CreateHost(static services => services.AddFoam());
        await host.StartAsync();
        Console.WriteLine("No startup check: the host started without the services");
        await host.StopAsync();
    }

    private static void CheckNamed(InvalidOperationException error, string service, string step)
    {
        var expected = $"No service of type 'Foam.AotTests.{service}' is registered for 'Foam.AotTests.{step}' at ";
        if (!error.Message.Contains(expected, StringComparison.Ordinal))
        {
            throw ThrowHelper.Unexpected("FOAM928 message", expected, error.Message);
        }
    }

    private static IHost CreateHost(Action<IServiceCollection> configure)
    {
        var builder = Host.CreateApplicationBuilder();
        // The host logs the content root, which would differ between the managed and the native run.
        builder.Logging.ClearProviders();
        configure(builder.Services);
        return builder.Build();
    }
}
