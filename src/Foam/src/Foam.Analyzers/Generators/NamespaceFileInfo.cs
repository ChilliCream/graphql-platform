using System.Collections.Immutable;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Stores the declarations and factory members selected for a generated namespace block.
/// </summary>
internal sealed record NamespaceFileInfo(
    string Name,
    ImmutableArray<StepFileInfo> Steps,
    ImmutableArray<StepFileInfo> Extensions,
    StepGroupInfo? Group)
{
    public string FactoryDeclaration => DeclareFactory(Group?.FactoryClass ?? "Steps", Group?.HasInternalFactoryClass);

    public string ChainDeclaration
        => DeclareFactory(Group?.ChainClass ?? "StepExtensions", Group?.HasInternalChainClass);

    public string? ExtensionBlock
        => Group is null ? null : "extension(global::" + (Name.Length == 0 ? "" : Name + ".") + Group.Path + ")";

    private static string DeclareFactory(string name, bool? isInternal)
        => (isInternal == true ? "internal" : "public") + " static partial class " + name;
}
