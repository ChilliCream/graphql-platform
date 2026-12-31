using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal readonly record struct ContainingTypeInfo(string Name, bool IsRecord)
{
    public string Declaration => $"partial {(IsRecord ? "record" : "class")} {CSharpIdentifier.Escape(Name)}";
}
