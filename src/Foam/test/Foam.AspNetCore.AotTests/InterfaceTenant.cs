namespace Foam.AspNetCore.AotTests;

internal sealed class InterfaceTenant : IBindTenant<InterfaceTenant>
{
    public string Name { get; set; } = "";
}
