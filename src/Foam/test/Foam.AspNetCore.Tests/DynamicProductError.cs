using System.Runtime.InteropServices;

namespace Foam.AspNetCore.Tests;

internal sealed class DynamicProductError : IDynamicInterfaceCastable
{
    public bool IsInterfaceImplemented(RuntimeTypeHandle interfaceType, bool throwIfNotImplemented)
        => interfaceType.Equals(typeof(IProductError).TypeHandle);

    public RuntimeTypeHandle GetInterfaceImplementation(RuntimeTypeHandle interfaceType)
        => typeof(Implementation).TypeHandle;

    [DynamicInterfaceCastableImplementation]
    private interface Implementation : IProductError;
}
