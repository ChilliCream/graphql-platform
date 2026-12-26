using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Helpers;

/// <summary>
/// Decides which declared errors Hot Chocolate can list in the errors of a mutation payload.
/// </summary>
internal static class GraphQLErrorType
{
    /// <summary>
    /// Gets whether the type can be an object type of the GraphQL schema whose fields say something about the error.
    /// </summary>
    public static bool CanBeGraphQLObject(this ITypeSymbol type)
        => type is INamedTypeSymbol
        {
            TypeKind: TypeKind.Class or TypeKind.Struct or TypeKind.Interface,
            IsTupleType: false,
            IsRefLikeType: false,
            OriginalDefinition.SpecialType: SpecialType.None
        } named
            && !IsCollection(named)
            && !IsSystemType(named)
            && !IsFactoryOfOtherError(named)
            // The schema has one type for the error, which ordinary resolvers use as well. Its fields cannot change,
            // and these would send what is written for a log, or a message that is no text.
            && !CanBeException(named)
            && !GetFields(named).Any(static field =>
                HoldsException(field.Type)
                || field.Member.Name == "Message" && field.Type.SpecialType != SpecialType.System_String
            )
            // A schema with an interface needs an object type for it, which the project can lack.
            && !HasField(named, static field => HoldsInterface(field.Type), [with(SymbolEqualityComparer.Default)]);

    /// <summary>
    /// Gets whether a field of the type, or of a type that its fields return, has arguments.
    /// </summary>
    public static bool HasFieldWithArguments(this ITypeSymbol type)
        => HasField(type, static field => HasArguments(field.Member), [with(SymbolEqualityComparer.Default)]);

    // Also looks at the fields of the types that the fields return.
    private static bool HasField(
        ITypeSymbol type,
        Func<(ISymbol Member, ITypeSymbol Type), bool> predicate,
        HashSet<ITypeSymbol> visited)
        => type switch
        {
            IArrayTypeSymbol array => HasField(array.ElementType, predicate, visited),
            INamedTypeSymbol named when visited.Add(named) =>
                named.TypeArguments.Any(argument => HasField(argument, predicate, visited))
                || named.TypeKind != TypeKind.Enum
                    && !IsSystemType(named)
                    && GetFields(named).Any(field => predicate(field) || HasField(field.Type, predicate, visited)),
            _ => false
        };

    private static bool HoldsInterface(ITypeSymbol type)
        => type switch
        {
            IArrayTypeSymbol array => HoldsInterface(array.ElementType),
            INamedTypeSymbol named =>
                named.TypeKind == TypeKind.Interface && !IsCollection(named) && !IsSystemType(named)
                || named.TypeArguments.Any(HoldsInterface),
            _ => false
        };

    // Hot Chocolate makes no field for 'Equals'.
    private static bool HasArguments(ISymbol member)
        => member is IMethodSymbol { ReturnsVoid: false, Name: not "Equals", Parameters.Length: > 0 };

    private static IEnumerable<(ISymbol Member, ITypeSymbol Type)> GetFields(INamedTypeSymbol type)
    {
        IEnumerable<INamedTypeSymbol> types =
            type.TypeKind == TypeKind.Interface ? [type, .. type.AllInterfaces] : [type];
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            types = types.Append(current);
        }
        return types
            .SelectMany(static item => item.GetMembers())
            .Where(static member =>
                member is { DeclaredAccessibility: Accessibility.Public, IsStatic: false }
                && !member.GetAttributes().Any(static attribute =>
                    attribute.AttributeClass?.ToDisplayString() == WellKnownTypes.GraphQLIgnoreAttribute
                )
            )
            .Select(static member => member switch
            {
                IPropertySymbol { IsIndexer: false } property => (property, property.Type),
                IMethodSymbol { MethodKind: MethodKind.Ordinary } method => (method, method.ReturnType),
                _ => default((ISymbol Member, ITypeSymbol Type)?)
            })
            .OfType<(ISymbol Member, ITypeSymbol Type)>();
    }

    private static bool HoldsException(ITypeSymbol type)
        => type switch
        {
            IArrayTypeSymbol array => HoldsException(array.ElementType),
            INamedTypeSymbol named =>
                named.ToDisplayString() == "System.Exception"
                || CanBeException(named)
                || named.TypeArguments.Any(HoldsException),
            _ => false
        };

    private static bool IsCollection(INamedTypeSymbol type)
        => type.AllInterfaces.Any(static item => item.SpecialType == SpecialType.System_Collections_IEnumerable);

    // A base type in an assembly that is not referenced could be an exception.
    private static bool CanBeException(INamedTypeSymbol type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (current.TypeKind == TypeKind.Error || current.ToDisplayString() == "System.Exception")
            {
                return true;
            }
        }
        return false;
    }

    // The properties of a type such as Uri or Guid are its value. Nobody wrote them for a client.
    private static bool IsSystemType(INamedTypeSymbol type)
        => type.ContainingNamespace.ToDisplayString() is var name
        && (name == "System" || name.StartsWith("System.", StringComparison.Ordinal));

    // Hot Chocolate calls the 'CreateErrorFrom' methods of a type and puts the types that they return into the schema.
    private static bool IsFactoryOfOtherError(INamedTypeSymbol type)
        => type
            .GetMembers("CreateErrorFrom")
            .OfType<IMethodSymbol>()
            .Any(method =>
                method is { DeclaredAccessibility: Accessibility.Public, Parameters.Length: 1 }
                && (!method.IsStatic
                    || method.ReturnType.SpecialType != SpecialType.System_Object
                        && !SymbolEqualityComparer.Default.Equals(method.ReturnType, type)));
}
