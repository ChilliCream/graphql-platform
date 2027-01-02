using System.Diagnostics.CodeAnalysis;

namespace Foam.AspNetCore.AotTests;

internal sealed class Repository
{
    public string Name => "repository";

    [RequiresUnreferencedCode("Uses reflection.")]
    [RequiresDynamicCode("Emits code.")]
    public void Load() { }

    public void Read([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type type) { }
}
