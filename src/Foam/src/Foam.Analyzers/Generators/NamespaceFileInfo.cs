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
    public bool HasFactories => Group is not null && Steps.Any(static step => !step.OmitFactory);

    public string FactoryDeclaration => DeclareFactory(Group!.FactoryClass, Group.HasInternalFactoryClass);

    public string ChainDeclaration => DeclareFactory(Group!.ChainClass, Group.HasInternalChainClass);

    public string ExtensionBlock
        => "extension(global::" + (Name.Length == 0 ? "" : Name + ".") + Group!.Path + ")";

    private static string DeclareFactory(string name, bool isInternal)
        => (isInternal ? "internal" : "public") + " static partial class " + name;
}
