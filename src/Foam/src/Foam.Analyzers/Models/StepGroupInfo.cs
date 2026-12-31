using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record StepGroupInfo(string Namespace, EquatableArray<ContainingTypeInfo> Types)
{
    public bool HasInternalFactoryClass { get; init; }

    public bool HasInternalChainClass { get; init; }

    public string Path => string.Join(".", Types.Select(static type => CSharpIdentifier.Escape(type.Name)));

    public string FactoryClass => string.Join("_", Types.Select(static type => type.Name)) + "Extensions";

    public string ChainClass => string.Join("_", Types.Select(static type => type.Name)) + "StepExtensions";
}
