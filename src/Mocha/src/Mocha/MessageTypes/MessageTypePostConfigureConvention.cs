namespace Mocha;

internal sealed class MessageTypePostConfigureConvention : IMessageTypeConfigurationConvention
{
    public void Configure(IMessagingConfigurationContext context, MessageTypeConfiguration configuration)
    {
        if (configuration is not { Identity: null, RuntimeType: { } runtimeType })
        {
            return;
        }

        if (!MessageType.IsTombstone(runtimeType))
        {
            configuration.Identity = context.Naming.GetMessageIdentity(runtimeType);
            return;
        }

        // The naming leaves out the namespace of a type argument, so two tombstones could share one.
        var deletedType = MessageType.Declare(context, runtimeType.GetGenericArguments()[0]);
        configuration.Identity = $"urn:message:mocha:tombstone[{deletedType.Identity}]";
    }

    public static readonly IConvention Instance = new MessageTypePostConfigureConvention();
}
