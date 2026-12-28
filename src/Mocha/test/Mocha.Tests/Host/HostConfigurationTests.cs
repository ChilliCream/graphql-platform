using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;
using Mocha.Transport.InMemory;

namespace Mocha.Tests;

public sealed class HostConfigurationTests
{
    [Fact]
    public async Task Host_Should_RunCallbacksInRegistrationOrder_When_OverloadsAreMixed()
    {
        // arrange
        var calls = new List<string>();
        var services = new ServiceCollection();
        services.AddMessageBus()
            .Host(host =>
            {
                calls.Add("first");
                host.ServiceName("first");
            })
            .Host((_, host) =>
            {
                calls.Add("second");
                host.ServiceName("second");
            })
            .Host(host =>
            {
                calls.Add("third");
                host.ServiceName("third");
            })
            .Host((_, host) =>
            {
                calls.Add("fourth");
                host.ServiceName("fourth");
            })
            .AddInMemory();
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetRequiredService<IMessagingRuntime>();

        // assert
        Assert.Equal(["first", "second", "third", "fourth"], calls);
        Assert.Equal("fourth", runtime.Host.ServiceName);
    }

    [Fact]
    public async Task Host_Should_LetTheOverloadWithoutServicesWin_When_ItIsRegisteredLast()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddMessageBus()
            .Host((sp, host) => host.ServiceName(sp.GetRequiredService<Settings>().Name))
            .Host(host => host.ServiceName("last"))
            .AddInMemory();
        services.AddSingleton(new Settings("from-services"));
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetRequiredService<IMessagingRuntime>();

        // assert
        Assert.Equal("last", runtime.Host.ServiceName);
    }

    [Fact]
    public async Task Host_Should_KeepValuesOfEarlierCallbacks_When_LaterCallbackSetsAnotherValue()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddMessageBus()
            .Host((_, host) => host.ServiceName("orders").ServiceVersion("1.2.3"))
            .Host((_, host) => host.ServiceVersion("2.0.0"))
            .AddInMemory();
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetRequiredService<IMessagingRuntime>();

        // assert
        Assert.Equal("orders", runtime.Host.ServiceName);
        Assert.Equal("2.0.0", runtime.Host.ServiceVersion);
    }

    [Fact]
    public async Task Host_Should_RunCallbackOncePerRegistration_When_SameCallbackIsRegisteredTwice()
    {
        // arrange
        var calls = 0;
        Action<IServiceProvider, IHostInfoDescriptor> configure = (_, host) =>
        {
            calls++;
            host.ServiceName("orders");
        };
        var services = new ServiceCollection();
        services.AddMessageBus().Host(configure).Host(configure).AddInMemory();
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetRequiredService<IMessagingRuntime>();
        provider.GetRequiredService<IMessagingRuntime>();

        // assert
        Assert.Equal(2, calls);
        Assert.Equal("orders", runtime.Host.ServiceName);
    }

    [Fact]
    public async Task Host_Should_NotRunCallback_Until_RuntimeIsResolved()
    {
        // arrange
        var calls = 0;
        var services = new ServiceCollection();
        services.AddMessageBus()
            .Host((sp, host) =>
            {
                calls++;
                host.ServiceName(sp.GetRequiredService<Settings>().Name);
            })
            .AddInMemory();
        services.AddSingleton(new Settings("registered-later"));
        await using var provider = services.BuildServiceProvider();
        var callsBeforeResolve = calls;

        // act
        var runtime = provider.GetRequiredService<IMessagingRuntime>();

        // assert
        Assert.Equal(0, callsBeforeResolve);
        Assert.Equal(1, calls);
        Assert.Equal("registered-later", runtime.Host.ServiceName);
    }

    [Fact]
    public async Task Host_Should_RunCallbackForEachProvider_When_CollectionIsBuiltTwice()
    {
        // arrange
        var names = new Queue<string>(["one", "two"]);
        var services = new ServiceCollection();
        services.AddMessageBus()
            .Host((_, host) => host.ServiceName(names.Dequeue()))
            .ConfigureMessageBus(bus => bus.AddTransport(new InMemoryMessagingTransport(_ => { })));
        await using var first = services.BuildServiceProvider();
        await using var second = services.BuildServiceProvider();

        // act
        var firstRuntime = first.GetRequiredService<IMessagingRuntime>();
        var secondRuntime = second.GetRequiredService<IMessagingRuntime>();

        // assert
        Assert.Equal("one", firstRuntime.Host.ServiceName);
        Assert.Equal("two", secondRuntime.Host.ServiceName);
    }

    [Fact]
    public async Task Host_Should_PassRootProvider_When_RuntimeIsResolvedFromScope()
    {
        // arrange
        IServiceProvider? captured = null;
        var services = new ServiceCollection();
        services.AddMessageBus().Host((sp, _) => captured = sp).AddInMemory();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();

        // act
        scope.ServiceProvider.GetRequiredService<IMessagingRuntime>();

        // assert
        Assert.Same(provider.GetRequiredService<IServiceProvider>(), captured);
        Assert.NotSame(scope.ServiceProvider, captured);
    }

    [Fact]
    public async Task Host_Should_Throw_When_CallbackResolvesScopedServiceAndScopesAreValidated()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddScoped<Tenant>();
        services.AddMessageBus()
            .Host((sp, host) => host.ServiceName(sp.GetRequiredService<Tenant>().Name))
            .AddInMemory();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            scope.ServiceProvider.GetRequiredService<IMessagingRuntime>);

        // assert
        Assert.Equal(
            $"Cannot resolve scoped service '{typeof(Tenant).FullName}' from root provider.",
            exception.Message);
    }

    [Fact]
    public async Task Host_Should_ResolveScopedServiceFromRoot_When_ScopesAreNotValidated()
    {
        // arrange
        Tenant? captured = null;
        var services = new ServiceCollection();
        services.AddScoped<Tenant>();
        services.AddMessageBus()
            .Host((sp, _) => captured = sp.GetRequiredService<Tenant>())
            .AddInMemory();
        await using var provider = services.BuildServiceProvider(validateScopes: false);
        await using var scope = provider.CreateAsyncScope();

        // act
        scope.ServiceProvider.GetRequiredService<IMessagingRuntime>();

        // assert
        Assert.Same(provider.GetRequiredService<Tenant>(), captured);
        Assert.NotSame(scope.ServiceProvider.GetRequiredService<Tenant>(), captured);
    }

    [Fact]
    public void Host_Should_Throw_When_CallbackWithServicesIsNull()
    {
        // arrange
        var builder = new ServiceCollection().AddMessageBus();

        // act
        var exception = Assert.Throws<ArgumentNullException>(
            () => builder.Host((Action<IServiceProvider, IHostInfoDescriptor>)null!));

        // assert
        Assert.Equal("configure", exception.ParamName);
    }

    private sealed record Settings(string Name);

    private sealed class Tenant
    {
        public string Name { get; } = "tenant";
    }
}
