using Microsoft.Extensions.DependencyInjection;
using Mocha.Sagas;
using Mocha.Transport.InMemory;

namespace Mocha.Tests;

public sealed class SagaFactoryRegistrationTests
{
    [Fact]
    public async Task AddSaga_Should_RegisterSagaWithConstructorArguments_When_FactoryCreatesIt()
    {
        // arrange
        var services = CreateServices(b => b.AddSaga(() => new LimitSaga(3)));
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        var saga = Assert.IsType<LimitSaga>(Assert.Single(runtime.Consumers.OfType<SagaConsumer>()).Saga);
        Assert.Equal(3, saga.Limit);
    }

    [Fact]
    public async Task AddSaga_Should_NotInvokeFactory_Until_RuntimeIsResolved()
    {
        // arrange
        var calls = 0;
        var services = CreateServices(b => b.AddSaga(() =>
        {
            calls++;
            return new LimitSaga(1);
        }));
        await using var provider = services.BuildServiceProvider();
        var callsBeforeResolve = calls;

        // act
        provider.GetMessagingRuntime();
        provider.GetMessagingRuntime();

        // assert
        Assert.Equal(0, callsBeforeResolve);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task AddSaga_Should_CreateFreshSaga_When_ProviderBuiltTwiceFromSameServiceCollection()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddInMemorySagas();
        var builder = services.AddMessageBus().AddSaga(() => new LimitSaga(1));
        builder.ConfigureMessageBus(static b => b.AddTransport(new InMemoryMessagingTransport(static _ => { })));
        await using var first = services.BuildServiceProvider();
        await using var second = services.BuildServiceProvider();

        // act
        var firstSaga = Assert.Single(first.GetMessagingRuntime().Consumers.OfType<SagaConsumer>()).Saga;
        var secondSaga = Assert.Single(second.GetMessagingRuntime().Consumers.OfType<SagaConsumer>()).Saga;

        // assert
        Assert.NotSame(firstSaga, secondSaga);
    }

    [Fact]
    public async Task AddSaga_Should_RegisterBothConcreteTypes_When_FactoriesShareDeclaredBaseType()
    {
        // arrange
        var services = CreateServices(b => b
            .AddSaga<Saga<LimitState>>(() => new LimitSaga(1))
            .AddSaga<Saga<LimitState>>(() => new OtherLimitSaga()));
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        Assert.Equal(
            [typeof(LimitSaga), typeof(OtherLimitSaga)],
            runtime.Consumers.OfType<SagaConsumer>()
                .Select(c => c.Saga.GetType())
                .OrderBy(t => t.Name, StringComparer.Ordinal));
    }

    [Fact]
    public async Task AddSaga_Should_Throw_When_TwoFactoriesReturnSameConcreteType()
    {
        // arrange
        var services = CreateServices(b => b
            .AddSaga<Saga<LimitState>>(() => new LimitSaga(1))
            .AddSaga(() => new LimitSaga(2)));
        await using var provider = services.BuildServiceProvider();

        // act
        var error = Assert.Throws<InvalidOperationException>(provider.GetRequiredService<IMessagingRuntime>);

        // assert
        Assert.Equal(
            $"More than one registration produced the saga type '{typeof(LimitSaga).FullName}'.",
            error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddSaga_Should_Throw_When_FactoryAndDefaultRegistrationProduceSameType(bool factoryFirst)
    {
        // arrange
        var services = CreateServices(b =>
        {
            if (factoryFirst)
            {
                b.AddSaga(() => new OtherLimitSaga()).AddSaga<OtherLimitSaga>();
            }
            else
            {
                b.AddSaga<OtherLimitSaga>().AddSaga(() => new OtherLimitSaga());
            }
        });
        await using var provider = services.BuildServiceProvider();

        // act
        var error = Assert.Throws<InvalidOperationException>(provider.GetRequiredService<IMessagingRuntime>);

        // assert
        Assert.Equal(
            $"More than one registration produced the saga type '{typeof(OtherLimitSaga).FullName}'.",
            error.Message);
    }

    [Fact]
    public async Task AddSaga_Should_RegisterOnce_When_DefaultRegistrationIsRepeated()
    {
        // arrange
        var services = CreateServices(b => b.AddSaga<OtherLimitSaga>().AddSaga<OtherLimitSaga>());
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        Assert.IsType<OtherLimitSaga>(Assert.Single(runtime.Consumers.OfType<SagaConsumer>()).Saga);
    }

    [Fact]
    public async Task AddSaga_Should_Throw_When_FactoryReturnsNull()
    {
        // arrange
        var services = CreateServices(b => b.AddSaga<LimitSaga>(() => null!));
        await using var provider = services.BuildServiceProvider();

        // act
        var error = Assert.Throws<InvalidOperationException>(provider.GetRequiredService<IMessagingRuntime>);

        // assert
        Assert.Equal("A saga factory returned null.", error.Message);
    }

    [Fact]
    public void AddSaga_Should_Throw_When_FactoryIsNull()
    {
        // arrange
        var builder = new ServiceCollection().AddMessageBus();

        // act
        var error = Assert.Throws<ArgumentNullException>(() => builder.AddSaga((Func<LimitSaga>)null!));

        // assert
        Assert.Equal("createSaga", error.ParamName);
    }

    private static ServiceCollection CreateServices(Action<IMessageBusHostBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddInMemorySagas();
        var builder = services.AddMessageBus();
        configure(builder);
        builder.AddInMemory();
        return services;
    }

    public sealed record OpenLimit(Guid Id);

    public sealed class LimitState : SagaStateBase;

    public sealed class LimitSaga(int limit) : Saga<LimitState>
    {
        public int Limit { get; } = limit;

        protected override void Configure(ISagaDescriptor<LimitState> descriptor)
        {
            descriptor.Initially().OnEvent<OpenLimit>().StateFactory(_ => new LimitState()).TransitionTo("Open");
            descriptor.During("Open").OnEvent<OpenLimit>().TransitionTo("Closed");
            descriptor.Finally("Closed");
        }
    }

    public sealed class OtherLimitSaga : Saga<LimitState>
    {
        protected override void Configure(ISagaDescriptor<LimitState> descriptor)
        {
            descriptor.Initially().OnEvent<OpenLimit>().StateFactory(_ => new LimitState()).TransitionTo("Open");
            descriptor.During("Open").OnEvent<OpenLimit>().TransitionTo("Closed");
            descriptor.Finally("Closed");
        }
    }
}
