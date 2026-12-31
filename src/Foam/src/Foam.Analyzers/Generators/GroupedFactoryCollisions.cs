using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Reserves grouped factory signatures in source order, including chained factories in the same holders.
/// </summary>
internal sealed class GroupedFactoryCollisions(Compilation compilation, CancellationToken cancellationToken)
{
    private readonly Dictionary<
        (string Namespace, string Holder, string Name, int Arity, int Inputs),
        List<StepIdentityInfo>
    > _factories = [];

    public InspectionInfo Inspect(InspectionInfo inspection)
    {
        if (inspection.Declaration is not { Shape: { Group: { } group, OmitFactory: false } shape } declaration)
        {
            return inspection;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var contract = declaration.Contract;
        var factory = group.FactoryClass;
        var chain = contract.Inputs is { Count: > 0 } && contract.Inputs[0].IsChild ? group.ChainClass : null;
        var holder = factory;
        var prior = FindConflict(factory);
        if (prior is null && chain is not null)
        {
            holder = chain;
            prior = FindConflict(chain);
        }
        if (prior is { } first
            && compilation.FindSourceStep(contract.Identity)?.ContainingType?.Locations.FirstOrDefault() is { } site)
        {
            var name = group.Namespace.Length == 0 ? holder : group.Namespace + "." + holder;
            var diagnostic = FoamDiagnosticBuilder
                .Create(Errors.ReservedStepType, site)
                .Step(contract.Namespace)
                .What(
                    string.Format(
                        GroupedFactoryCollisions_Inspect_What,
                        first.Namespace,
                        contract.Namespace,
                        contract.Name,
                        name))
                .Guide(GroupedFactoryCollisions_Inspect_Guide)
                .Build();
            return inspection with
            {
                Declaration = declaration with { Shape = shape with { OmitFactory = true } },
                Diagnostics = new([.. inspection.Diagnostics, diagnostic])
            };
        }

        Remember(factory);
        if (chain is not null)
        {
            Remember(chain);
        }
        return inspection;

        StepIdentityInfo? FindConflict(string container)
        {
            if (_factories.TryGetValue(
                    (group.Namespace, container, contract.Name, contract.Arity, contract.Inputs.Count),
                    out var entries))
            {
                foreach (var entry in entries)
                {
                    if (entry.Namespace != contract.Namespace
                        && HasSameParameters(entry, contract.Identity))
                    {
                        return entry;
                    }
                }
            }
            return null;
        }

        void Remember(string container)
        {
            var key = (group.Namespace, container, contract.Name, contract.Arity, contract.Inputs.Count);
            if (!_factories.TryGetValue(key, out var entries))
            {
                _factories.Add(key, entries = []);
            }
            entries.Add(contract.Identity);
        }
    }

    private bool HasSameParameters(StepIdentityInfo first, StepIdentityInfo second)
    {
        if (compilation.FindSourceStep(first) is not { } left
            || compilation.FindSourceStep(second) is not { } right)
        {
            return false;
        }

        // Use the same type parameters for both signatures, independent of their authored names.
        if (right.Arity != 0)
        {
            right = right.Construct(left.TypeParameters.Cast<ITypeSymbol>().ToArray());
        }
        if (StepConstructorInspector.FindSourceConstructor(left, cancellationToken) is not { } leftConstructor
            || StepConstructorInspector.FindSourceConstructor(right, cancellationToken) is not { } rightConstructor
            || leftConstructor.Parameters.Length != rightConstructor.Parameters.Length)
        {
            return false;
        }
        for (var i = 0; i < leftConstructor.Parameters.Length; i++)
        {
            if (!compilation
                    .ClassifyCommonConversion(leftConstructor.Parameters[i].Type, rightConstructor.Parameters[i].Type)
                    .IsIdentity)
            {
                return false;
            }
        }
        return true;
    }
}
