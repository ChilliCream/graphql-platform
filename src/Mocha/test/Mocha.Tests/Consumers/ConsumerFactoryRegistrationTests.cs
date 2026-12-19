using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.InMemory;

namespace Mocha.Tests;

public sealed class ConsumerFactoryRegistrationTests
{
    [Fact]
    public async Task AddConsumer_Should_ApplyConfiguration_When_FactoryCreatesConsumer()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddMessageBus()
            .AddConsumer(() => new NamedConsumer(typeof(FirstMarker)), d => d.Name("configured"))
            .AddInMemory();
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        var consumer = Assert.Single(runtime.Consumers, c => c.Identity == typeof(FirstMarker));
        Assert.Equal("configured", consumer.Name);
        Assert.Equal(
            typeof(Ping),
            Assert.Single(runtime.Router.GetInboundByConsumer(consumer)).MessageType!.RuntimeType);
    }

    [Fact]
    public async Task AddConsumer_Should_NotInvokeFactoryOrConfiguration_Until_RuntimeIsResolved()
    {
        // arrange
        var calls = new List<string>();
        var services = new ServiceCollection();
        services.AddMessageBus()
            .AddConsumer(
                () =>
                {
                    calls.Add("factory");
                    return new NamedConsumer(typeof(FirstMarker));
                },
                _ => calls.Add("configure"))
            .AddInMemory();
        await using var provider = services.BuildServiceProvider();
        var callsBeforeResolve = calls.ToArray();

        // act
        provider.GetMessagingRuntime();
        provider.GetMessagingRuntime();

        // assert
        Assert.Empty(callsBeforeResolve);
        Assert.Equal(["factory", "configure"], calls);
    }

    [Fact]
    public async Task AddConsumer_Should_CreateAndConfigureFreshConsumer_When_ProviderBuiltTwice()
    {
        // arrange
        var configured = 0;
        var services = new ServiceCollection();
        var builder = services.AddMessageBus()
            .AddConsumer(() => new NamedConsumer(typeof(FirstMarker)), d => d.Name($"build-{++configured}"));
        builder.ConfigureMessageBus(static b => b.AddTransport(new InMemoryMessagingTransport(static _ => { })));
        await using var first = services.BuildServiceProvider();
        await using var second = services.BuildServiceProvider();

        // act
        var firstConsumer = Assert.Single(
            first.GetMessagingRuntime().Consumers,
            c => c.Identity == typeof(FirstMarker));
        var secondConsumer = Assert.Single(
            second.GetMessagingRuntime().Consumers,
            c => c.Identity == typeof(FirstMarker));

        // assert
        Assert.NotSame(firstConsumer, secondConsumer);
        Assert.Equal("build-1", firstConsumer.Name);
        Assert.Equal("build-2", secondConsumer.Name);
    }

    [Fact]
    public async Task AddConsumer_Should_ConfigureEachConsumer_When_FactoriesHaveDifferentIdentities()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddMessageBus()
            .AddConsumer(() => new NamedConsumer(typeof(FirstMarker)), d => d.Name("first"))
            .AddConsumer(() => new NamedConsumer(typeof(SecondMarker)), d => d.Name("second"))
            .AddInMemory();
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        Assert.Equal("first", Assert.Single(runtime.Consumers, c => c.Identity == typeof(FirstMarker)).Name);
        Assert.Equal("second", Assert.Single(runtime.Consumers, c => c.Identity == typeof(SecondMarker)).Name);
    }

    [Fact]
    public async Task AddConsumer_Should_KeepFirstConsumerAndApplyBothConfigurations_When_IdentityIsRepeated()
    {
        // arrange
        var calls = new List<string>();
        var first = new NamedConsumer(typeof(FirstMarker));
        var second = new NamedConsumer(typeof(FirstMarker));
        var services = new ServiceCollection();
        services.AddMessageBus()
            .AddConsumer(
                () => first,
                d =>
                {
                    calls.Add("first");
                    d.Name("first");
                })
            .AddConsumer(
                () => second,
                d =>
                {
                    calls.Add("second");
                    d.Name("second");
                })
            .AddInMemory();
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        var consumer = Assert.Single(runtime.Consumers, c => c.Identity == typeof(FirstMarker));
        Assert.Same(first, consumer);
        Assert.Equal(["first", "second"], calls);
        Assert.Equal("second", consumer.Name);
    }

    [Fact]
    public async Task AddConsumer_Should_Throw_When_FactoryReturnsNull()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddMessageBus().AddConsumer(() => null!, _ => { }).AddInMemory();
        await using var provider = services.BuildServiceProvider();

        // act
        var error = Assert.Throws<ArgumentNullException>(provider.GetRequiredService<IMessagingRuntime>);

        // assert
        Assert.Equal("consumer", error.ParamName);
    }

    [Fact]
    public void AddConsumer_Should_Throw_When_FactoryOrConfigurationIsNull()
    {
        // arrange
        var builder = new ServiceCollection().AddMessageBus();

        // act
        var factory = Assert.Throws<ArgumentNullException>(() => builder.AddConsumer(null!, _ => { }));
        var configure = Assert.Throws<ArgumentNullException>(
            () => builder.AddConsumer(() => new NamedConsumer(typeof(FirstMarker)), null!));

        // assert
        Assert.Equal("consumerFactory", factory.ParamName);
        Assert.Equal("configure", configure.ParamName);
    }

    public sealed record Ping;

    private sealed class FirstMarker;

    private sealed class SecondMarker;

    private sealed class NamedConsumer(Type identity) : Consumer(identity)
    {
        protected override void Configure(IConsumerDescriptor descriptor)
            => descriptor.Name(Identity.Name).AddRoute(r => r.MessageType(typeof(Ping)));

        protected override ValueTask ConsumeAsync(IConsumeContext context) => default;
    }
}
