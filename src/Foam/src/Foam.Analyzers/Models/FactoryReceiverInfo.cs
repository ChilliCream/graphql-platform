using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Models;

internal readonly record struct FactoryReceiverInfo(
    string Namespace,
    bool CanContainSourceFactory,
    EquatableArray<AssemblyIdentity> Assemblies = default)
{
    public bool IsGroup { get; init; }

    public string? ImportedFactory { get; init; }
}
