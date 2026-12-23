#nullable disable

namespace HotChocolate.Utilities.Introspection;

internal sealed class TypeRef
{
    public TypeKind Kind { get; set; }
    public string Name { get; set; }
    public TypeRef OfType { get; set; }
}
