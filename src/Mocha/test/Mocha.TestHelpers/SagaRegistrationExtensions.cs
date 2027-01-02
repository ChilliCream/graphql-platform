using Microsoft.Extensions.DependencyInjection;
using Mocha.Sagas;

namespace Mocha.TestHelpers;

public static class SagaRegistrationExtensions
{
    /// <summary>
    /// Registers a saga that <paramref name="createSaga"/> creates on each runtime build.
    /// </summary>
    public static IMessageBusHostBuilder AddSaga<TSaga>(
        this IMessageBusHostBuilder builder,
        Func<TSaga> createSaga)
        where TSaga : Saga
    {
        builder.Services.Configure<MessageBusSetup>(
            builder.Name,
            setup => setup.ConfigureMessageBus.Add(bus => bus.AddSaga(createSaga)));

        return builder;
    }
}
