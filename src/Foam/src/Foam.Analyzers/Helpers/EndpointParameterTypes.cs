using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Helpers;

/// <summary>
/// Walks the types that ASP.NET Core may bind for the parameters of an inline handler.
/// </summary>
internal static class EndpointParameterTypes
{
    public static IEnumerable<Binding> Read(
        IParameterSymbol parameter,
        Compilation compilation,
        INamedTypeSymbol? asParameters)
    {
        var group = HasAttribute(parameter, asParameters);
        var type = Normalize(parameter.Type);
        var canName = CanName(type, compilation);
        var constructor = group && canName && type is INamedTypeSymbol named ? FindConstructor(named) : null;
        yield return new(parameter, parameter.Type, type, group, canName, IsBound: true, constructor, null);
        if (!group || !canName)
        {
            yield break;
        }

        for (var current = type as INamedTypeSymbol; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is IPropertySymbol
                    {
                        DeclaredAccessibility: Accessibility.Public,
                        IsStatic: false,
                        IsIndexer: false
                    } property)
                {
                    var propertyType = Normalize(property.Type);
                    var argument = constructor?.Parameters.FirstOrDefault(parameter =>
                        string.Equals(parameter.Name, property.Name, StringComparison.OrdinalIgnoreCase)
                        && SymbolEqualityComparer.Default.Equals(parameter.Type, property.Type)
                    );
                    var bound = constructor is { Parameters.IsEmpty: false }
                        ? argument is not null
                        : property.SetMethod is { DeclaredAccessibility: Accessibility.Public };
                    yield return new(
                        property,
                        property.Type,
                        propertyType,
                        IsGroup: false,
                        CanName(propertyType, compilation),
                        bound,
                        null,
                        argument);
                }
            }
        }
    }

    private static IMethodSymbol? FindConstructor(INamedTypeSymbol type)
    {
        var constructors = type
            .InstanceConstructors.Where(method =>
                method.DeclaredAccessibility == Accessibility.Public
                && !(type.IsValueType && method.IsImplicitlyDeclared && method.Parameters.IsEmpty)
            )
            .ToArray();
        return constructors.Length == 1
            ? constructors[0]
            : constructors.FirstOrDefault(static method => method.Parameters.IsEmpty);
    }

    public static IEnumerable<INamedTypeSymbol> BinderInterfaces(INamedTypeSymbol type)
        => type.AllInterfaces.Where(DeclaresBinder);

    public static bool DeclaresBinder(INamedTypeSymbol contract)
        => contract
            .GetMembers("BindAsync")
            .Any(static member => member is IMethodSymbol { IsStatic: true, IsAbstract: false })
        || contract
            .GetMembers("TryParse")
            .Any(static member =>
                member
                    is IMethodSymbol
                {
                    IsStatic: true,
                    IsAbstract: false,
                    IsExtern: false,
                    Parameters.Length: > 0
                } method
                && method.Parameters[0].Type.SpecialType == SpecialType.System_String
            );

    public static bool HasAttribute(ISymbol? symbol, INamedTypeSymbol? attribute)
        => attribute is not null
        && symbol?.GetAttributes().Any(data => SymbolEqualityComparer.Default.Equals(data.AttributeClass, attribute))
            == true;

    public static bool CanName(ITypeSymbol type, Compilation compilation)
        => type switch
        {
            INamedTypeSymbol { TypeKind: not TypeKind.Error, IsAnonymousType: false, IsFileLocal: false } named =>
                compilation.IsSymbolAccessibleWithin(named, compilation.Assembly)
                    && (named.ContainingType is null || CanName(named.ContainingType, compilation))
                    && named.TypeArguments.All(argument => CanName(argument, compilation)),
            IArrayTypeSymbol array => CanName(array.ElementType, compilation),
            _ => false
        };

    private static ITypeSymbol Normalize(ITypeSymbol type)
    {
        while (type is IArrayTypeSymbol array)
        {
            type = array.ElementType;
        }
        return UnwrapNullable(type);
    }

    public static ITypeSymbol UnwrapNullable(ITypeSymbol type)
        => type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : type;

    public readonly record struct Binding(
        ISymbol Source,
        ITypeSymbol AuthoredType,
        ITypeSymbol Type,
        bool IsGroup,
        bool CanName,
        bool IsBound,
        IMethodSymbol? Constructor,
        IParameterSymbol? ConstructorParameter);
}
