using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Models;

/// <summary>
/// Identifies a static type and its standard implicit reference conversions.
/// </summary>
internal sealed record FlowTypeInfo(
    string Name,
    string DisplayName,
    AssemblyIdentity? Assembly,
    EquatableArray<FlowTypeInfo> Arguments,
    EquatableArray<TypeVarianceInfo> Variance)
{
    public bool IsReferenceType { get; init; }

    public bool IsObject { get; init; }

    /// <summary>
    /// The type is <c>dynamic</c>, described as the <c>object</c> that it is at run time.
    /// </summary>
    public bool IsDynamic { get; init; }

    public bool IsArray { get; init; }

    public bool IsSZArray { get; init; }

    public bool IsInvariantArrayInterface { get; init; }

    public EquatableArray<FlowTypeInfo> ReferenceTargets { get; init; }

    public string? RuntimeName { get; init; }

    /// <summary>
    /// The type as diagnostics show it, minimally qualified like C# source.
    /// </summary>
    public string? AuthoredName { get; init; }

    public bool IsString { get; init; }

    /// <summary>
    /// The type is <c>bool</c>, <c>char</c> or a built-in number.
    /// </summary>
    public bool IsBuiltInValue { get; init; }

    public bool IsTypeParameter { get; init; }

    public bool ContainsTypeParameter { get; init; }

    public bool HasIncompleteIdentity { get; init; }

    /// <summary>
    /// The paths of the members through which a use of the value can change it.
    /// </summary>
    public EquatableArray<string> WritingMembers { get; init; }

    public bool ContainsDynamic => IsDynamic || Arguments.Any(static argument => argument.ContainsDynamic);

    public bool ContainsObject => IsObject || Arguments.Any(static argument => argument.ContainsObject);

    public bool CanPassTo(FlowTypeInfo target)
    {
        if (IsSameType(target)
            || IsReferenceType
                && (target.IsObject || HasVariantConversion(target) || HasArrayInterfaceConversion(target)))
        {
            return true;
        }

        foreach (var referenceTarget in ReferenceTargets)
        {
            if (referenceTarget.IsSameType(target) || referenceTarget.HasVariantConversion(target))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// C# has no implicit conversion. Answers false when these types alone cannot tell, as for a conversion that a
    /// type declares.
    /// </summary>
    public bool CannotPassTo(FlowTypeInfo target)
        => IsString && target.IsBuiltInValue || IsBuiltInValue && target.IsString;

    private bool HasArrayInterfaceConversion(FlowTypeInfo target)
        => IsSZArray
        && target.IsInvariantArrayInterface
        && (Arguments[0].IsSameType(target.Arguments[0]) || CanConvertReference(Arguments[0], target.Arguments[0]));

    private bool HasVariantConversion(FlowTypeInfo target)
    {
        if (!HasSameDefinition(target))
        {
            return false;
        }
        if (IsArray)
        {
            return CanConvertReference(Arguments[0], target.Arguments[0]);
        }
        if (Variance.Count != Arguments.Count)
        {
            return false;
        }

        for (var i = 0; i < Arguments.Count; i++)
        {
            var source = Arguments[i];
            var destination = target.Arguments[i];
            if (!source.IsSameType(destination)
                && !(
                    Variance[i].Kind switch
                    {
                        VarianceKind.Out => CanConvertReference(source, destination),
                        VarianceKind.In => CanConvertReference(destination, source),
                        _ => false
                    }))
            {
                return false;
            }
        }
        return true;
    }

    private static bool CanConvertReference(FlowTypeInfo source, FlowTypeInfo target)
        => source.IsReferenceType && target.IsReferenceType && source.CanPassTo(target);

    public bool IsSameType(FlowTypeInfo other)
    {
        if (!HasSameDefinition(other))
        {
            return false;
        }
        for (var i = 0; i < Arguments.Count; i++)
        {
            if (!Arguments[i].IsSameType(other.Arguments[i]))
            {
                return false;
            }
        }
        return true;
    }

    private bool HasSameDefinition(FlowTypeInfo other)
        => Name == other.Name && Equals(Assembly, other.Assembly) && Arguments.Count == other.Arguments.Count;
}
