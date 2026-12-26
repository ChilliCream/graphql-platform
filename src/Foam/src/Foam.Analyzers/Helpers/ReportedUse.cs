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
        => type.FindReportedPart(compilation) is not null;

    /// <summary>
    /// Finds the first type in the name of the type that is reported in the project.
    /// </summary>
    public static INamedTypeSymbol? FindReportedPart(this ITypeSymbol type, Compilation compilation)
        => type.FindPart(part => FindTypeMark(part, compilation) is not null);

    /// <summary>
    /// Finds the first type in the name of the type that is a compiler error, which a pragma cannot turn off.
    /// </summary>
    public static INamedTypeSymbol? FindUseError(this ITypeSymbol type)
        => type.FindPart(static part =>
            part.GetAttributes().Any(static item =>
                item.AttributeClass?.ToDisplayString() == Obsolete
                && item.ConstructorArguments is { Length: 2 } arguments
                && arguments[1].Value is true
            ));

    /// <summary>
    /// Gets how the type itself is marked, such as <c>obsolete</c>, or null when its use is not reported.
    /// </summary>
    public static string? FindTypeMark(INamedTypeSymbol type, Compilation compilation)
        => FindMark(type, compilation) ?? FindAssemblyMark(type, compilation);

    /// <summary>
    /// Gets how the property is marked, such as <c>obsolete</c>, or null when reading it is not reported.
    /// </summary>
    public static string? FindReportedUse(this IPropertySymbol property, Compilation compilation)
    {
        // For an override, the compiler looks at the property that it replaces.
        for (var current = property; current is not null; current = current.OverriddenProperty)
        {
            var mark = FindMark(current, compilation)
                ?? FindMark(current.GetMethod, compilation)
                ?? FindAssemblyMark(current, compilation);
            if (mark is not null)
            {
                return mark;
            }

            // The other attributes of a type do not count for a member that a derived type inherits.
            for (var type = current.ContainingType; type is not null; type = type.ContainingType)
            {
                if (IsMarked(type, RequiresPreviewFeatures, compilation))
                {
                    return Describe(RequiresPreviewFeatures);
                }
            }
        }
        return null;
    }

    private static string? FindAssemblyMark(ISymbol symbol, Compilation compilation)
        => FindMark(symbol.ContainingAssembly, compilation) ?? FindMark(symbol.ContainingModule, compilation);

    private static string? FindMark(ISymbol? symbol, Compilation compilation)
    {
        foreach (var attribute in new[] { Obsolete, Experimental, RequiresPreviewFeatures })
        {
            if (IsMarked(symbol, attribute, compilation))
            {
                return Describe(attribute);
            }
        }
        return null;
    }

    private static string Describe(string attribute)
        => attribute switch
        {
            Obsolete => "obsolete",
            Experimental => "experimental",
            _ => "a preview feature"
        };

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
