using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Helpers;

/// <summary>
/// Finds the types and properties that the author marked so that the compiler or an analyzer reports each use. A use in
/// generated code would be a diagnostic that the user cannot fix.
/// </summary>
internal static class ReportedUse
{
    private const string Obsolete = "System.ObsoleteAttribute";
    private const string Experimental = "System.Diagnostics.CodeAnalysis.ExperimentalAttribute";
    private const string RequiresPreviewFeatures = "System.Runtime.Versioning.RequiresPreviewFeaturesAttribute";

    /// <summary>
    /// Gets whether the name of the type is reported in the project.
    /// </summary>
    public static bool IsUseReported(this ITypeSymbol type, Compilation compilation)
        => HasPart(type, part => IsMarked(part, compilation) || IsAssemblyMarked(part, compilation));

    /// <summary>
    /// Gets whether the name of the type is a compiler error that a pragma cannot turn off.
    /// </summary>
    public static bool IsUseError(this ITypeSymbol type)
        => HasPart(
            type,
            static part => part.GetAttributes().Any(static item =>
                item.AttributeClass?.ToDisplayString() == Obsolete
                && item.ConstructorArguments is { Length: 2 } arguments
                && arguments[1].Value is true
            ));

    /// <summary>
    /// Gets whether reading the property is reported in the project.
    /// </summary>
    public static bool IsUseReported(this IPropertySymbol property, Compilation compilation)
    {
        // For an override, the compiler looks at the property that it replaces.
        for (var current = property; current is not null; current = current.OverriddenProperty)
        {
            if (IsMarked(current, compilation)
                || IsMarked(current.GetMethod, compilation)
                || IsAssemblyMarked(current, compilation))
            {
                return true;
            }

            // The other attributes of a type do not count for a member that a derived type inherits.
            for (var type = current.ContainingType; type is not null; type = type.ContainingType)
            {
                if (IsMarked(type, RequiresPreviewFeatures, compilation))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool HasPart(ITypeSymbol type, Func<INamedTypeSymbol, bool> predicate)
        => type switch
        {
            IArrayTypeSymbol array => HasPart(array.ElementType, predicate),
            INamedTypeSymbol named =>
                predicate(named)
                || named.ContainingType is { } containing && HasPart(containing, predicate)
                || named.TypeArguments.Any(argument => HasPart(argument, predicate)),
            _ => false
        };

    private static bool IsAssemblyMarked(ISymbol symbol, Compilation compilation)
        => IsMarked(symbol.ContainingAssembly, compilation) || IsMarked(symbol.ContainingModule, compilation);

    private static bool IsMarked(ISymbol? symbol, Compilation compilation)
        => IsMarked(symbol, Obsolete, compilation)
        || IsMarked(symbol, Experimental, compilation)
        || IsMarked(symbol, RequiresPreviewFeatures, compilation);

    // Nothing is reported in a project whose own assembly has the attribute.
    private static bool IsMarked(ISymbol? symbol, string attribute, Compilation compilation)
        => HasAttribute(symbol, attribute) && !HasAttribute(compilation.Assembly, attribute);

    private static bool HasAttribute(ISymbol? symbol, string attribute)
        => symbol?.GetAttributes().Any(item =>
            item.AttributeClass is { } type
            && attribute.EndsWith(type.Name, StringComparison.Ordinal)
            && type.ToDisplayString() == attribute
        ) is true;
}
