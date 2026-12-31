using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Binding;

/// <summary>
/// Indexes the grouped factories of one source namespace for static imports and chained calls.
/// </summary>
internal sealed class GroupedFactories
{
    private readonly ILookup<string, INamedTypeSymbol> _groups;
    private readonly ILookup<string, INamedTypeSymbol> _wrappers;

    public GroupedFactories(INamespaceSymbol scope, KnownTypeSymbols symbols, CancellationToken cancellationToken)
    {
        var groups = new List<(string Name, INamedTypeSymbol Group)>();
        var wrappers = new List<INamedTypeSymbol>();
        foreach (var type in scope.GetTypeMembers())
        {
            Read(type);
        }
        _groups = groups.ToLookup(static item => item.Name, static item => item.Group, StringComparer.Ordinal);
        _wrappers = wrappers.ToLookup(static step => step.Name, StringComparer.Ordinal);

        void Read(INamedTypeSymbol type)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (type is not { TypeKind: TypeKind.Class, Arity: 0, IsFileLocal: false }
                || type.HasAttribute(symbols.StepAttribute)
                || type.GetFactoryAccessibility() == Accessibility.Private)
            {
                return;
            }

            string? factory = null;
            foreach (var step in type.FindSteps(symbols.StepAttribute))
            {
                if (step.IsFileLocal
                    || step.IsAbstract
                    || step.GetFactoryAccessibility() == Accessibility.Private)
                {
                    continue;
                }

                factory ??= step.GetStepGroup()!.FactoryClass;
                if (StepConstructorInspector.FindSourceConstructor(step, cancellationToken)
                        is { Parameters.Length: > 0 } ctor
                    && ctor.Parameters[0].Type.IsDefinition(symbols.Step))
                {
                    wrappers.Add(step);
                }
            }
            if (factory is not null)
            {
                groups.Add((factory, type));
            }
            foreach (var nested in type.GetTypeMembers())
            {
                Read(nested);
            }
        }
    }

    public IEnumerable<INamedTypeSymbol> FindGroups(string name) => _groups[name];

    public IEnumerable<INamedTypeSymbol> FindWrappers(string name) => _wrappers[name];
}
