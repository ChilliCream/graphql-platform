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

    /// <summary>
    /// The number of consecutive array or framework collection types in this declared type and its element types.
    /// </summary>
    public int CollectionIterationDepth { get; init; }

    public bool IsInvariantArrayInterface { get; init; }

    public EquatableArray<FlowTypeInfo> ReferenceTargets { get; init; }

    public string? RuntimeName { get; init; }

    /// <summary>
    /// The type as the fact of a condition, or <c>null</c> if a type parameter is left in it or generated code cannot
    /// name it.
    /// </summary>
    public string? Fact { get; init; }

    public EquatableArray<string> PrivateFactScopes { get; init; }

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

    /// <summary>
    /// The type without the <c>?</c> that its name ends with.
    /// </summary>
    public FlowTypeInfo WithoutNull()
    {
        if (!DisplayName.EndsWith("?", StringComparison.Ordinal))
        {
            return this;
        }

        // A value type with a '?' is a Nullable<T>, so the type without it is the argument.
        var type = IsReferenceType || IsTypeParameter ? this : Arguments[0];
        return type with
        {
            DisplayName = Trim(DisplayName)!,
            RuntimeName = Trim(RuntimeName),
            Fact = Trim(Fact),
            PrivateFactScopes = PrivateFactScopes,
            AuthoredName = Trim(AuthoredName)
        };

        static string? Trim(string? name)
            => name?.EndsWith("?", StringComparison.Ordinal) == true ? name.Substring(0, name.Length - 1) : name;
    }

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

    /// <summary>
    /// The type is the other one, or has it in a type argument.
    /// </summary>
    public bool Contains(FlowTypeInfo other)
        => IsSameType(other) || Arguments.Any(argument => argument.Contains(other));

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
