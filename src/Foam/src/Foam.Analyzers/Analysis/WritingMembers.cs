using System.Collections.Immutable;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Lists the methods through which a use of a struct can change it. A getter and an implicit <c>GetEnumerator</c>
/// read the struct in ordinary code, so one that changes it is not detected.
/// </summary>
internal static class WritingMembers
{
    private const int MaxDepth = 5;
    private const string AnyMember = "*";

    /// <summary>
    /// Reads the paths, from the value, of the methods that run on the value and are not declared readonly.
    /// </summary>
    public static IEnumerable<string> Read(ITypeSymbol type)
    {
        var paths = new SortedSet<string>(StringComparer.Ordinal);
        if (!type.IsReadOnly)
        {
            Read(type, "", isRef: false, [], paths);
        }
        return paths;
    }

    /// <summary>
    /// Whether the paths that <see cref="Read(ITypeSymbol)"/> gives for a type contain the path of a use.
    /// </summary>
    public static bool Contains(EquatableArray<string> paths, string path)
    {
        // A field, a getter or an exempt method behind the end of the walk is only read.
        var member = path.Substring(path.LastIndexOf('.') + 1);
        var runsMember =
            member == VariableUse.Span
            || member.EndsWith("()", StringComparison.Ordinal) && !IsExempt(member.Substring(0, member.Length - 2));
        foreach (var known in paths)
        {
            if (known == path
                || runsMember
                    && known.EndsWith(AnyMember, StringComparison.Ordinal)
                    && path.StartsWith(known.Substring(0, known.Length - AnyMember.Length), StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Whether the type declares a method of the name that can write the value that it runs on.
    /// </summary>
    public static bool Declares(ITypeSymbol type, string member) => ReadDeclared(type).Contains(member);

    /// <summary>
    /// Whether the member can write the variable that it runs on. Its body is not read: it can change without
    /// the declarations of its file changing, which would not run the generator again.
    /// </summary>
    public static bool CanWriteReceiver(IMethodSymbol method)
    {
        // A deconstruction names the extension method itself, a call names its reduced form.
        if ((method.ReducedFrom ?? method) is { IsExtensionMethod: true } extension)
        {
            return extension.Parameters[0].RefKind == RefKind.Ref;
        }
        if (method.ContainingType is { IsExtension: true, ExtensionParameter: { } receiver })
        {
            return receiver.RefKind == RefKind.Ref;
        }
        // Methods declared on reference types (Enum, ValueType, Object) do not write the value.
        return !method.IsStatic
            && !method.IsReadOnly
            && method.MethodKind != MethodKind.PropertyGet
            && method.ContainingType is { IsValueType: true, IsReadOnly: false }
            && !IsExempt(method.Name);
    }

    // These read the struct in ordinary code, so one that changes it is not detected.
    private static bool IsExempt(string method) => method is "Equals" or "GetHashCode" or "ToString" or "CompareTo";

    /// <summary>
    /// Finds the types that can have the last member of the path. There is none when a copy or a reference on the
    /// path ends the storage of the value, and more than one when indexers of different types can be meant.
    /// </summary>
    public static IReadOnlyList<ITypeSymbol> FindReceivers(ITypeSymbol type, string path)
    {
        var members = path.Split('.');
        List<ITypeSymbol> types = [type];
        for (var i = 0; i < members.Length - 1; i++)
        {
            var member = members[i];
            types =
            [
                .. types
                    .SelectMany(ReadParts)
                    .Where(part => part.Name == member && part.Type.IsValueType)
                    .Select(static part => part.Type)
            ];
        }
        return types;
    }

    /// <summary>
    /// Finds the type of the part of the value that a reference with the path refers to, also when the part is
    /// readonly. There is none when the path leads to a copy or out of the value.
    /// </summary>
    public static ITypeSymbol? FindStorage(ITypeSymbol type, string path)
    {
        var part = type;
        foreach (var member in path.Split('.'))
        {
            if (member == VariableUse.Reference)
            {
                break;
            }
            part = part is not { IsReferenceType: false } ? null
                : member == VariableUse.Indexer && InlineArrayElement(part) is { } element ? element
                : part.GetMembers()
                    .Select(symbol =>
                        symbol switch
                        {
                            IFieldSymbol { IsStatic: false } field when field.Name == member => field.Type,
                            IPropertySymbol { IsStatic: false, RefKind: not RefKind.None } property
                                when (property.IsIndexer ? VariableUse.Indexer : property.Name) == member
                                    && (property.GetMethod is { IsReadOnly: false }
                                        || ReferenceFlow.TakesReceiver(property)) => property.Type,
                            _ => null
                        }
                    )
                    .FirstOrDefault(static found => found is not null);
        }
        return part;
    }

    private static void Read(
        ITypeSymbol type,
        string prefix,
        bool isRef,
        ImmutableArray<ITypeSymbol> outer,
        SortedSet<string> paths)
    {
        foreach (var member in ReadDeclared(type))
        {
            paths.Add(prefix + member);
        }

        // A ref can lead back to the type or to an ever larger construction of it, so the walk must end somewhere.
        // Behind the end, every method counts as one that can write.
        var isLast =
            outer.Length == MaxDepth
            || isRef && outer.Contains(type.OriginalDefinition, SymbolEqualityComparer.Default);
        outer = outer.Add(type.OriginalDefinition);
        foreach (var part in ReadParts(type))
        {
            if (part.Type is not INamedTypeSymbol { TypeKind: TypeKind.Struct, IsReadOnly: false })
            {
                continue;
            }

            var path = prefix + part.Name + ".";
            if (isLast)
            {
                paths.Add(path + AnyMember);
            }
            else
            {
                Read(part.Type, path, part.IsRef, outer, paths);
            }
        }
    }

    private static IEnumerable<string> ReadDeclared(ITypeSymbol type)
    {
        foreach (var member in type.GetMembers())
        {
            if (member is IMethodSymbol { MethodKind: MethodKind.Ordinary } method
                && CanWriteReceiver(method))
            {
                yield return method.Name + "()";
            }
        }
        if (InlineArrayElement(type) is not null)
        {
            yield return VariableUse.Span;
        }
        if (HasRuntimeAttribute(type, "UnionAttribute"))
        {
            foreach (var test in type.GetMembers().OfType<IMethodSymbol>().Where(IsWritingCaseTest))
            {
                yield return CaseOf(test.Parameters[0].Type);
                // A pattern whose type is not known can ask for any case.
                yield return VariableUse.UnionCase;
            }
        }
    }

    // A union can implement TryGetValue explicitly, for the interface that lists its members.
    private static bool IsWritingCaseTest(IMethodSymbol method)
        => method is { ReturnType.SpecialType: SpecialType.System_Boolean, Parameters.Length: 1 }
        && method.Parameters[0].RefKind == RefKind.Out
        && (
            method.ExplicitInterfaceImplementations.Any(static member => member.Name == "TryGetValue")
            || method is { Name: "TryGetValue", DeclaredAccessibility: Accessibility.Public })
        && CanWriteReceiver(method);

    /// <summary>
    /// Names the case of a union that has the type. The name leaves out type arguments, because a case can hold a
    /// variant type.
    /// </summary>
    public static string CaseOf(ITypeSymbol type)
        => VariableUse.UnionCase
        + type switch
        {
            IArrayTypeSymbol => "[]",
            IDynamicTypeSymbol => nameof(Object),
            INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable => nullable
                .TypeArguments[0]
                .MetadataName,
            _ => type.MetadataName
        };

    // The members whose storage is part of the value, or can be because they return a ref. The ref of a readonly
    // getter cannot lead back to the value.
    private static IEnumerable<(string Name, ITypeSymbol Type, bool IsRef)> ReadParts(ITypeSymbol type)
    {
        foreach (var member in type.GetMembers())
        {
            switch (member)
            {
                case IFieldSymbol { IsStatic: false, IsReadOnly: false } field:
                    yield return (field.Name, field.Type, false);
                    break;
                case IPropertySymbol { IsStatic: false, ReturnsByRef: true, GetMethod.IsReadOnly: false } property:
                    yield return (property.IsIndexer ? VariableUse.Indexer : property.Name, property.Type, true);
                    break;
            }
        }
        if (InlineArrayElement(type) is { } element)
        {
            yield return (VariableUse.Indexer, element, false);
        }
    }

    /// <summary>
    /// Reads the element type of an inline array.
    /// </summary>
    public static ITypeSymbol? InlineArrayElement(ITypeSymbol type)
        => HasRuntimeAttribute(type, "InlineArrayAttribute")
            ? type.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(static field => !field.IsStatic)?.Type
            : null;

    private static bool HasRuntimeAttribute(ITypeSymbol type, string name)
        => type.GetAttributes()
            .Any(attribute =>
                attribute.AttributeClass is { ContainingNamespace: { Name: "CompilerServices" } } found
                && found.Name == name
            );
}
