using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Reads type identities without retaining compilation symbols in the plan.
/// </summary>
internal static class FlowTypeInspector
{
    private enum ReferenceExpansion
    {
        Omit,
        Include
    }

    private const int MaxVarianceDepth = 4;
    private static readonly ConditionalWeakTable<Compilation, ConcurrentDictionary<ITypeSymbol, FlowTypeInfo>> s_types =
        new();

    public static FlowTypeInfo? Read(Compilation compilation, ITypeSymbol? type, INamedTypeSymbol? owner = null)
    {
        if (type is null or { TypeKind: TypeKind.Error or TypeKind.Dynamic })
        {
            return null;
        }

        var types = s_types.GetValue(compilation, static _ => new(SymbolEqualityComparer.IncludeNullability));
        if (!types.TryGetValue(type, out var flow))
        {
            var names = GeneratedTypeNames.For(compilation);
            flow = Create(
                KnownTypeSymbols.GetOrCreate(compilation),
                type,
                ReferenceExpansion.Include,
                MaxVarianceDepth,
                runtimeName: names.Format(type, runtime: true)) with
            {
                AuthoredName = type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                Fact = OpenConditions.FindFact(type, compilation),
                CollectionIterationDepth = ForEachTypes.ReadCollectionIterationDepth(compilation, type)
            };
            if (names.WriteAlias(type, out _) is { } display)
            {
                flow = flow with
                {
                    DisplayName = type is INamedTypeSymbol { IsGenericType: false } ? display.TrimEnd('?') : display
                };
            }
            flow = types.GetOrAdd(type, flow);
        }
        return
            owner is { ContainingType: not null }
            && flow.Fact is null
            && OpenConditions.FindFact(type, compilation, owner) is { } fact
            ? flow with { Fact = fact, PrivateFactScopes = new(PrivateConditionScopes.Read(type)) }
            : flow;
    }

    internal static string TypeParameterName(ITypeParameterSymbol parameter)
        => parameter.ContainingSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
        + "!"
        + parameter.Ordinal;

    private static FlowTypeInfo Create(
        KnownTypeSymbols symbols,
        ITypeSymbol type,
        ReferenceExpansion references,
        int varianceDepth,
        HashSet<ITypeSymbol>? ancestors = null,
        string? runtimeName = null)
    {
        ITypeSymbol? definitionToExpand = null;
        if (references == ReferenceExpansion.Include && type.IsReferenceType)
        {
            ancestors ??= [with(SymbolEqualityComparer.Default)];
            var originalDefinition = type.OriginalDefinition;
            if (ancestors.Add(originalDefinition))
            {
                definitionToExpand = originalDefinition;
            }
        }

        EquatableArray<FlowTypeInfo> arguments = default;
        EquatableArray<TypeVarianceInfo> variance = default;
        var definition = type;
        if (type is INamedTypeSymbol named)
        {
            named = named.TupleUnderlyingType ?? named;
            definition = named.OriginalDefinition;
            if (named.IsGenericType)
            {
                var types = named.TypeArguments;
                var values = new List<FlowTypeInfo>(types.Length + 1);
                for (var i = 0; i < types.Length; i++)
                {
                    var canVary = varianceDepth > 0 && named.TypeParameters[i].Variance != VarianceKind.None;
                    values.Add(
                        Create(
                            symbols,
                            types[i],
                            canVary ? ReferenceExpansion.Include : ReferenceExpansion.Omit,
                            canVary ? varianceDepth - 1 : 0,
                            ancestors));
                }
                arguments = new(values);
                variance = new(
                    named.TypeParameters.Select(static parameter => new TypeVarianceInfo(parameter.Variance)));
                if (named.ContainingType is { IsGenericType: true } containingType)
                {
                    arguments = new([
                        Create(symbols, containingType, ReferenceExpansion.Omit, 0, ancestors),
                        .. arguments
                    ]);
                    variance = new([new(VarianceKind.None), .. variance]);
                }
            }
        }

        var name = definition switch
        {
            IArrayTypeSymbol { Rank: 1, IsSZArray: false } => "[*]",
            IArrayTypeSymbol array => "[" + new string(',', array.Rank - 1) + "]",
            ITypeParameterSymbol parameter => TypeParameterName(parameter),
            _ => definition.WithNullableAnnotation(NullableAnnotation.NotAnnotated).TypeName()
        };
        if (type is IArrayTypeSymbol arrayType)
        {
            var element = Create(
                symbols,
                arrayType.ElementType,
                varianceDepth > 0 ? ReferenceExpansion.Include : ReferenceExpansion.Omit,
                Math.Max(0, varianceDepth - 1),
                ancestors);
            arguments = new([element]);
        }

        List<FlowTypeInfo>? targets = null;
        if (definitionToExpand is not null)
        {
            for (var baseType = type.BaseType; baseType is not null; baseType = baseType.BaseType)
            {
                (targets ??= []).Add(Create(symbols, baseType, ReferenceExpansion.Omit, varianceDepth, ancestors));
            }
            foreach (var @interface in type.AllInterfaces)
            {
                (targets ??= []).Add(Create(symbols, @interface, ReferenceExpansion.Omit, varianceDepth, ancestors));
            }
            ancestors!.Remove(definitionToExpand);
        }

        var displayName = type is INamedTypeSymbol { IsGenericType: false } ? name : type.TypeName();
        return new(name, displayName, definition.ContainingAssembly?.Identity, arguments, variance)
        {
            IsReferenceType = type.IsReferenceType,
            IsObject = type.SpecialType == SpecialType.System_Object,
            IsDynamic = type.TypeKind == TypeKind.Dynamic,
            IsArray = type is IArrayTypeSymbol,
            IsSZArray = type is IArrayTypeSymbol { IsSZArray: true },
            IsInvariantArrayInterface =
                definition.SpecialType
                    is SpecialType.System_Collections_Generic_IList_T
                        or SpecialType.System_Collections_Generic_ICollection_T,
            ReferenceTargets = targets is null ? default : new(targets),
            IsString = type.SpecialType == SpecialType.System_String,
            IsBuiltInValue = type.SpecialType is >= SpecialType.System_Boolean and <= SpecialType.System_Double,
            IsTypeParameter = type is ITypeParameterSymbol,
            ContainsTypeParameter =
                type is ITypeParameterSymbol || arguments.Any(static argument => argument.ContainsTypeParameter),
            HasIncompleteIdentity =
                type.TypeKind == TypeKind.Error && !type.IsGeneratedUnion(symbols)
                || type is INamedTypeSymbol { IsAnonymousType: true }
                || arguments.Any(static argument => argument.HasIncompleteIdentity),
            WritingMembers = type.IsValueType ? new(WritingMembers.Read(type)) : default,
            RuntimeName = runtimeName
        };
    }
}
