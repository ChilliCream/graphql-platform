using System.Diagnostics.CodeAnalysis;

namespace Mocha;

public static class NestedMessageTypeConfigurationExtensions
{
    [RequiresUnreferencedCode("Register each nested message type with AddMessage<T>() for AOT compatibility.")]
    public static IMessageBusBuilder AddNestedMessageTypes(this IMessageBusBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ConfigureFeature(static f => f.GetOrSet<NestedMessageTypeFeature>());

        return builder;
    }

    [RequiresUnreferencedCode("Register each nested message type with AddMessage<T>() for AOT compatibility.")]
    public static IMessageBusHostBuilder AddNestedMessageTypes(this IMessageBusHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ConfigureMessageBus(static x => x.AddNestedMessageTypes());

        return builder;
    }
}
