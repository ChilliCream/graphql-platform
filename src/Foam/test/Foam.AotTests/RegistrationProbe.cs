using Microsoft.Extensions.DependencyInjection;

namespace Foam.AotTests;

internal sealed class RegistrationProbe : IServiceProvider, IServiceProviderIsService
{
    public bool IsService(Type serviceType) => false;

    public object? GetService(Type serviceType) => throw new NotSupportedException();
}
