using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Xml.Linq;
using HotChocolate.Types.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using static Microsoft.CodeAnalysis.SymbolDisplayFormat;
using static Microsoft.CodeAnalysis.SymbolDisplayMiscellaneousOptions;

namespace HotChocolate.Types.Analyzers.Helpers;

public static class SymbolExtensions
{
    private static readonly SymbolDisplayFormat s_format =
        FullyQualifiedFormat.AddMiscellaneousOptions(
            IncludeNullableReferenceTypeModifier);

    public static string GetName(this ISymbol symbol)
    {
        var name = GetNameFromAttribute(symbol);

        if (string.IsNullOrEmpty(name))
        {
            name = symbol.Name;
        }

        return name!;
    }

    public static MethodDescription GetDescription(this IMethodSymbol method)
        => method.GetDescription(null);

    public static MethodDescription GetDescription(this IMethodSymbol method, Compilation? compilation)
    {
        var (methodDescription, isFromAttribute) = ResolveDescriptionCore(method, compilation, ExtractSummaryDescriptionFunc());

        // Process parameter descriptions
        var parameters = method.Parameters;
        var paramDescriptions = ImmutableArray.CreateBuilder<(string?, bool)>(parameters.Length);

        foreach (var param in parameters)
        {
            var paramDesc = compilation?.GetDescription(param);
            var paramDescription = paramDesc?.Description ?? GetDescriptionFromAttribute(param);
            var paramIsFromAttribute = paramDesc?.IsDescriptionFromAttribute
                ?? (paramDescription != null && GetDescriptionFromAttribute(param) != null);
            var commentXml = method.GetDocumentationCommentXml();

            if (paramDescription == null && !string.IsNullOrEmpty(commentXml))
            {
                try
                {
                    var doc = XDocument.Parse(commentXml);
                    var paramDoc = ExtractParameterDescriptionFunc(param)(doc);

                    paramDescription = GeneratorUtils.NormalizeXmlDocumentation(paramDoc);
                    paramIsFromAttribute = false;
                }
                catch
                {
                    // XML documentation parsing is best-effort only.
                    // Malformed XML is ignored and we fall back to no description.
                }
            }

            paramDescriptions.Add((paramDescription, paramIsFromAttribute));
        }

        return new MethodDescription(methodDescription, paramDescriptions.ToImmutable(), isFromAttribute);
    }

    public static PropertyDescription? GetDescription(this IPropertySymbol property)
        => property.GetDescription(null);

    public static PropertyDescription? GetDescription(this IPropertySymbol property, Compilation? compilation)
    {
        var (result, isFromAttribute) = ResolveDescriptionCore(property, compilation, ExtractSummaryDescriptionFunc());
        return result is null ? null : new PropertyDescription(result, isFromAttribute);
    }

    public static ParameterDescription? GetDescription(this IParameterSymbol parameter)
        => parameter.GetDescription(null);

    public static ParameterDescription? GetDescription(this IParameterSymbol parameter, Compilation? compilation)
    {
        var (result, isFromAttribute) = ResolveDescriptionCore(parameter, compilation, ExtractParameterDescriptionFunc(parameter));
        return result is null ? null : new ParameterDescription(result, isFromAttribute);
    }

    public static string? GetDescription(this INamedTypeSymbol type)
        => type.GetDescription(null);

    public static string? GetDescription(this INamedTypeSymbol type, Compilation? compilation)
        => ResolveDescriptionCore(type, compilation, ExtractSummaryDescriptionFunc()).Description;

    private static (string? Description, bool IsFromAttribute) ResolveDescriptionCore(
        ISymbol symbol,
        Compilation? compilation,
        Func<XDocument, string?> xmlExtractor)
    {
        // 1. Attribute-based
        var description = GetDescriptionFromAttribute(symbol);
        if (description != null)
        {
            return (description, true);
        }

        // 2. Inheritance-aware resolution when compilation is available
        if (compilation != null)
        {
            return (GetDocumentationWithInheritance(symbol, compilation, xmlExtractor), false);
        }

        // 3. Fallback to simple XML extraction without inheritdoc support
        var xml = symbol.GetDocumentationCommentXml();
        if (string.IsNullOrEmpty(xml))
        {
            return (null, false);
        }

        try
        {
            var doc = XDocument.Parse(xml);
            var extracted = xmlExtractor(doc);
            return (GeneratorUtils.NormalizeXmlDocumentation(extracted), false);
        }
        catch
        {
            // XML documentation parsing is best-effort only.
            // Malformed XML is ignored and we fall back to no description.
            return (null, false);
        }
    }

    public static string? GetDescriptionFromAttribute(this ISymbol symbol)
    {
        var attribute = symbol.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass?.Name == "GraphQLDescriptionAttribute");

        if (attribute?.ConstructorArguments.Length > 0)
        {
            var value = attribute.ConstructorArguments[0].Value as string;
            return string.IsNullOrEmpty(value) ? null : value;
        }

        return null;
    }

    private static string? GetNameFromAttribute(ISymbol symbol)
    {
        var attribute = symbol.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass?.Name == "GraphQLNameAttribute");

        if (attribute?.ConstructorArguments.Length > 0)
        {
            var value = attribute.ConstructorArguments[0].Value as string;
            return string.IsNullOrEmpty(value) ? null : value;
        }

        return null;
    }

    /// <summary>
    /// Extracts the relevant XML documentation, resolving tags with semantic relevance (f. e. inheritdoc or see).
    /// </summary>
    private static string? GetDocumentationWithInheritance(
        ISymbol symbol,
        Compilation compilation,
        Func<XDocument, string?> documentationSelector)
    {
        var visited = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        return GetDocumentationWithInheritanceCore(symbol, compilation, visited, documentationSelector);
    }

    /// <summary>
    /// Core implementation with cycle detection.
    /// </summary>
    private static string? GetDocumentationWithInheritanceCore(
        ISymbol symbol,
        Compilation compilation,
        HashSet<ISymbol> visited,
        Func<XDocument, string?> documentationSelector)
    {
        var doc = GetXmlDocumentationElement(symbol, compilation, visited);
        if (doc == null)
        {
            return null;
        }

        var summaryText = documentationSelector(doc);

        if (symbol is IMethodSymbol or IPropertySymbol or IFieldSymbol)
        {
            summaryText += GetReturnsText(doc);
            summaryText += GetExceptionText(doc);
        }

        return GeneratorUtils.NormalizeXmlDocumentation(summaryText);

        static string GetReturnsText(XDocument doc)
        {
            var returns = doc.Descendants("returns").FirstOrDefault()?.Value;
            return string.IsNullOrEmpty(returns)
                ? string.Empty
                : "\n\n**Returns:**\n" + returns;
        }

        static string GetExceptionText(XDocument doc)
        {
            var exceptions = doc.Descendants("exception")
                .Where(x =>
                    !string.IsNullOrEmpty(x.Value)
                    && !string.IsNullOrEmpty(x.Attribute("code")?.Value))
                .Select((e, i) => (Element: e, Index: i + 1))
                .Select(x => $"{x.Index}. {x.Element.Attribute("code").Value}: {x.Element.Value}")
                .ToArray();

            return exceptions.Length == 0
                ? string.Empty
                : "\n\n**Errors:**\n" + string.Join("\n", exceptions);
        }
    }

    private static XDocument? GetXmlDocumentationElement(
        ISymbol symbol,
        Compilation compilation,
        HashSet<ISymbol> visited)
    {
        var docSymbol = symbol is IParameterSymbol ? symbol.ContainingSymbol : symbol;

        // Prevent infinite recursion
        if (!visited.Add(docSymbol))
        {
            return null;
        }

        var xml = GetXmlDocumentationFromSyntax(symbol);
        if (string.IsNullOrEmpty(xml))
        {
            return null;
        }

        try
        {
            var doc = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);

            // Materialize relevant XML elements (-> replace their element with the actual textual representation)
            MaterializeInheritdocElements(doc);
            MaterializeSeeElements(doc);
            MaterializeParamRefElements(doc);
            return doc;
        }
        catch
        {
            // XML documentation parsing is best-effort only.
            return null;
        }

        void MaterializeInheritdocElements(XDocument xDocument)
        {
            foreach (var inheritdocElement in xDocument.Descendants("inheritdoc").ToArray())
            {
                if (inheritdocElement == null)
                {
                    continue;
                }

                XDocument? inheritedDoc = null;

                // Check for cref attribute (explicit reference)
                var crefAttr = inheritdocElement.Attribute("cref");
                if (crefAttr != null)
                {
                    var referencedSymbol = ResolveDocumentationId(crefAttr.Value, compilation, symbol);
                    if (referencedSymbol != null)
                    {
                        inheritedDoc = GetXmlDocumentationElement(referencedSymbol, compilation, visited);
                    }
                }
                else
                {
                    // No cref - resolve from base class or interface
                    var baseMember = FindBaseMember(symbol);
                    if (baseMember != null)
                    {
                        inheritedDoc = GetXmlDocumentationElement(baseMember, compilation, visited);
                    }
                }

                if (inheritedDoc != null)
                {
                    // Inheritdoc has no well-defined specification, f. e. see:
                    // https://github.com/dotnet/csharplang/issues/313,
                    // https://github.com/dotnet/roslyn/issues/68879,
                    // https://github.com/dotnet/roslyn/discussions/50192 and many others

                    // For this reason we are programming our own lookup version, which is also the recommended way:
                    // "[The] best option is to implement your own version [...]"
                    // https://github.com/dotnet/roslyn/discussions/50192#discussioncomment-254793

                    // The following rules are used by at last Visual Studio and Rider and docfx:
                    // On root level, the entire doc header is copied,
                    // whereas within any other element, only the doc of this element is inherited.
                    if (inheritdocElement.Parent == xDocument.Root)
                    {
                        // <inheritdoc /> is at root level → inherit everything
                        // Only exception: "Already defined tags on the current member aren't overridden by the inherited ones."
                        // (see: https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/xmldoc/recommended-tags#inheritdoc)
                        // No further processing is done, see: https://github.com/dotnet/csharplang/issues/313#issuecomment-1009379408
                        var existing = xDocument.Descendants();
                        var toInherit = inheritedDoc.Element("member")?.Descendants();

                        var nodesToInherit = toInherit?.Where(inherited => !AlreadyExists(inherited, existing));
                        inheritdocElement.ReplaceWith(nodesToInherit);
                    }
                    else
                    {
                        // <inheritdoc /> is inside another element (summary, returns, etc.)
                        // Find the matching element in the inherited doc and replace it.
                        // Note that the content of the matching element is also trimmed.
                        var parent = inheritdocElement.Parent!;
                        var parentName = parent.Name;

                        XElement? replacement;
                        switch (parentName.LocalName)
                        {
                            case "param":
                                replacement = MatchByAttribute(parent, inheritedDoc, "param", "name");
                                break;
                            case "exception":
                                replacement = MatchByAttribute(parent, inheritedDoc, "exception", "cref");
                                break;
                            default:
                                replacement = inheritedDoc.Descendants(parentName).FirstOrDefault();
                                break;
                        }

                        inheritdocElement.ReplaceWith(replacement?.Value.Trim());
                    }
                }
            }

            return;

            static XElement? MatchByAttribute(XElement parent, XDocument inheritedDoc, string elementName, string attr)
            {
                var identifier = parent.Attribute(attr)?.Value;
                return inheritedDoc
                    .Descendants(elementName)
                    .FirstOrDefault(e => e.Attribute(attr)?.Value == identifier);
            }

            static bool AlreadyExists(XElement inherited, IEnumerable<XElement> existingElements)
            {
                if (inherited.Name == "param")
                {
                    var name = inherited.Attribute("name")?.Value;
                    return existingElements.Any(e =>
                        e.Name == "param"
                        && e.Attribute("name")?.Value == name);
                }

                if (inherited.Name == "exception")
                {
                    var cref = inherited.Attribute("cref")?.Value;
                    return existingElements.Any(e =>
                        e.Name == "exception"
                        && e.Attribute("cref")?.Value == cref);
                }

                return existingElements.Any(e => e.Name == inherited.Name);
            }
        }

        static void MaterializeSeeElements(XDocument xDocument)
        {
            foreach (var seeElement in xDocument.Descendants("see").ToArray())
            {
                if (seeElement == null)
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(seeElement.Value))
                {
                    seeElement.ReplaceWith(seeElement.Value);
                    continue;
                }

                var attribute = seeElement.Attribute("langword") ?? seeElement.Attribute("href");
                if (attribute != null)
                {
                    seeElement.ReplaceWith(attribute.Value);
                    continue;
                }

                attribute = seeElement.Attribute("cref");
                if (attribute?.Value != null)
                {
                    var index = attribute.Value.LastIndexOf('.');
                    seeElement.ReplaceWith(attribute.Value.Substring(index + 1));
                }
            }
        }

        static void MaterializeParamRefElements(XDocument xDocument)
        {
            foreach (var paramref in xDocument.Descendants("paramref").ToArray())
            {
                var attribute = paramref?.Attribute("name");
                if (attribute != null)
                {
                    paramref!.ReplaceWith(attribute.Value);
                }
            }
        }
    }

    private static string? GetXmlDocumentationFromSyntax(ISymbol symbol)
    {
        // Note: One currently can't use GetDocumentationCommentXml in source generators.
        // See https://github.com/dotnet/roslyn/issues/23673
        var syntax = symbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        while (syntax is VariableDeclaratorSyntax vds)
        {
            syntax = vds.Parent?.Parent;
        }

        while (syntax is ParameterSyntax ps)
        {
            syntax = ps.Parent?.Parent;
        }

        if (syntax == null || syntax.SyntaxTree.Options.DocumentationMode == DocumentationMode.None)
        {
            // See https://github.com/dotnet/roslyn/issues/58210,
            // for DocumentationMode.None we can't reliably extract the XML doc header.
            return null;
        }

        var trivia = syntax.GetLeadingTrivia();
        StringBuilder? builder = null;
        foreach (var comment in trivia)
        {
            if (comment.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia)
                || comment.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia))
            {
                var stringComment = comment.ToString();
                foreach (var s in stringComment.Split('\n'))
                {
                    builder ??= new StringBuilder();
                    builder.Append(s.TrimStart().Replace("///", string.Empty));
                    builder.Append('\n');
                }
            }
        }

        return builder?
            .Insert(0, "<member>")
            .Append("</member>")
            .ToString();
    }

    /// <summary>
    /// Finds the base member (from base class or interface) that this symbol overrides or implements.
    /// </summary>
    private static ISymbol? FindBaseMember(ISymbol symbol)
    {
        // Check method override
        if (symbol is IMethodSymbol method)
        {
            if (method.OverriddenMethod != null)
            {
                return method.OverriddenMethod;
            }

            // Check interface implementation
            var interfaceMember = FindInterfaceMember(method);
            if (interfaceMember != null)
            {
                return interfaceMember;
            }
        }

        // Check property override
        if (symbol is IPropertySymbol property)
        {
            if (property.OverriddenProperty != null)
            {
                return property.OverriddenProperty;
            }

            // Check interface implementation
            var interfaceMember = FindInterfaceMember(property);
            if (interfaceMember != null)
            {
                return interfaceMember;
            }
        }

        return null;
    }

    /// <summary>
    /// Finds the interface member that this method implements.
    /// </summary>
    private static IMethodSymbol? FindInterfaceMember(IMethodSymbol method)
    {
        var containingType = method.ContainingType;
        if (containingType == null)
        {
            return null;
        }

        foreach (var @interface in containingType.AllInterfaces)
        {
            foreach (var member in @interface.GetMembers())
            {
                if (member is IMethodSymbol interfaceMethod
                    && interfaceMethod.Name == method.Name
                    && method.Equals(containingType.FindImplementationForInterfaceMember(interfaceMethod), SymbolEqualityComparer.Default))
                {
                    return interfaceMethod;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Finds the interface member that this property implements.
    /// </summary>
    private static IPropertySymbol? FindInterfaceMember(IPropertySymbol property)
    {
        var containingType = property.ContainingType;
        if (containingType == null)
        {
            return null;
        }

        foreach (var @interface in containingType.AllInterfaces)
        {
            foreach (var member in @interface.GetMembers())
            {
                if (member is IPropertySymbol interfaceProperty
                    && interfaceProperty.Name == property.Name
                    && property.Equals(containingType.FindImplementationForInterfaceMember(interfaceProperty), SymbolEqualityComparer.Default))
                {
                    return interfaceProperty;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Resolves a documentation ID (cref value) to a symbol.
    /// Handles format like "T:Namespace.Type", "M:Namespace.Type.Method", "T:Namespace.Type`1", etc.
    /// </summary>
    private static ISymbol? ResolveDocumentationId(string documentationId, Compilation compilation, ISymbol contextSymbol)
    {
        if (string.IsNullOrEmpty(documentationId))
        {
            return null;
        }

        if (documentationId.Length > 1 && documentationId[1] == ':')
        {
            documentationId = documentationId.Substring(2);
        }

        var result = compilation.GetTypeByMetadataName(documentationId) ??
            ResolveMemberSymbol(documentationId, compilation) ??
            ResolveMethodSymbol(documentationId, compilation);

        var @namespace = contextSymbol.ContainingNamespace?.ToString();
        if (result == null && !string.IsNullOrEmpty(@namespace) && !documentationId.StartsWith(@namespace))
        {
            documentationId = @namespace + "." + documentationId;
            result = compilation.GetTypeByMetadataName(documentationId) ??
                ResolveMemberSymbol(documentationId, compilation) ??
                ResolveMethodSymbol(documentationId, compilation);
        }

        return result;
    }

    private static ISymbol? ResolveMethodSymbol(string documentationId, Compilation compilation)
    {
        if (string.IsNullOrEmpty(documentationId))
        {
            return null;
        }

        var openParenthesisIndex = documentationId.LastIndexOf('(');
        var qualifiedName = openParenthesisIndex >= 0
            ? documentationId.Substring(0, openParenthesisIndex)
            : documentationId;

        var lastDotIndex = qualifiedName.LastIndexOf('.');
        if (lastDotIndex < 0)
        {
            return null;
        }

        var typeName = qualifiedName.Substring(0, lastDotIndex);
        var methodName = qualifiedName.Substring(lastDotIndex + 1);

        var typeSymbol = ResolveTypeSymbol(typeName, compilation);

        return typeSymbol?
            .GetMembers(methodName)
            .OfType<IMethodSymbol>()
            .FirstOrDefault(m => m.ToString() == documentationId);
    }

    private static ISymbol? ResolveMemberSymbol(string documentationId, Compilation compilation)
    {
        var lastDotIndex = documentationId.LastIndexOf('.');
        if (lastDotIndex < 0)
        {
            return null;
        }

        var typeName = documentationId.Substring(0, lastDotIndex);
        var memberName = documentationId.Substring(lastDotIndex + 1);

        var typeSymbol = ResolveTypeSymbol(typeName, compilation);
        return typeSymbol?.GetMembers(memberName).FirstOrDefault();
    }

    private static INamedTypeSymbol? ResolveTypeSymbol(string typeName, Compilation compilation)
    {
        // Non-nested type
        var symbol = compilation.GetTypeByMetadataName(typeName);
        if (symbol != null)
        {
            return symbol;
        }

        // Nested type
        var nestedName = typeName;
        while (true)
        {
            var lastDot = nestedName.LastIndexOf('.');
            if (lastDot < 0)
            {
                return null;
            }

            nestedName = nestedName.Remove(lastDot, 1).Insert(lastDot, "+");
            symbol = compilation.GetTypeByMetadataName(nestedName);
            if (symbol != null)
            {
                return symbol;
            }
        }
    }

    public static bool IsNullableType(this ITypeSymbol typeSymbol)
        => typeSymbol.IsNullableRefType() || typeSymbol.IsNullableValueType();

    public static bool IsNullableRefType(this ITypeSymbol typeSymbol)
        => typeSymbol is
        {
            IsReferenceType: true,
            NullableAnnotation: NullableAnnotation.Annotated
        };

    public static bool IsNullableValueType(this ITypeSymbol typeSymbol)
        => typeSymbol is INamedTypeSymbol
        {
            IsGenericType: true,
            OriginalDefinition.SpecialType: SpecialType.System_Nullable_T
        };

    public static string PrintNullRefQualifier(this ITypeSymbol typeSymbol)
        => typeSymbol.IsNullableRefType() ? "?" : string.Empty;

    public static string ToAssemblyQualified(this ITypeSymbol typeSymbol)
    {
        var assemblyName = typeSymbol.ContainingAssembly?.Name ?? "UnknownAssembly";
        var typeFullName = typeSymbol.ToDisplayString();
        return $"{assemblyName}::{typeFullName}";
    }

    public static string ToFullyQualified(this ITypeSymbol typeSymbol)
        => typeSymbol.ToDisplayString(FullyQualifiedFormat);

    public static string ToFullyQualifiedWithNullRefQualifier(this ITypeSymbol typeSymbol)
        => typeSymbol.ToDisplayString(s_format);

    public static string ToNullableFullyQualifiedWithNullRefQualifier(this ITypeSymbol typeSymbol)
    {
        if (typeSymbol.IsValueType)
        {
            return typeSymbol.ToFullyQualifiedWithNullRefQualifier();
        }

        var value = typeSymbol.ToFullyQualifiedWithNullRefQualifier();
        return value.Length > 0 && value[value.Length - 1] != '?' ? value + "?" : value;
    }

    public static string ToClassNonNullableFullyQualifiedWithNullRefQualifier(this ITypeSymbol typeSymbol)
    {
        var value = typeSymbol.ToFullyQualifiedWithNullRefQualifier();
        return !typeSymbol.IsValueType && value.Length > 0 && value[value.Length - 1] == '?'
            ? value.Substring(0, value.Length - 1)
            : value;
    }

    public static bool IsParent(this IParameterSymbol parameter)
        => parameter.IsThis
            || parameter
                .GetAttributes()
                .Any(static t => t.AttributeClass?.ToDisplayString() == WellKnownAttributes.ParentAttribute);

    public static bool IsIgnored(this ISymbol member)
        => member.GetAttributes()
            .Any(static t => t.AttributeClass?.ToDisplayString() == WellKnownAttributes.GraphQLIgnoreAttribute);

    public static bool IsCancellationToken(this IParameterSymbol parameter)
        => parameter.Type.ToDisplayString() == WellKnownTypes.CancellationToken;

    public static bool IsClaimsPrincipal(this IParameterSymbol parameter)
        => parameter.Type.ToDisplayString() == WellKnownTypes.ClaimsPrincipal;

    public static bool IsDocumentNode(this IParameterSymbol parameter)
        => parameter.Type.ToDisplayString() == WellKnownTypes.DocumentNode;

    public static bool IsFieldNode(this IParameterSymbol parameter)
        => parameter.Type.ToDisplayString() == WellKnownTypes.FieldNode;

    public static bool IsOutputField(this IParameterSymbol parameterSymbol, Compilation compilation)
    {
        var type = compilation.GetTypeByMetadataName(WellKnownTypes.OutputField);
        return type != null && compilation.ClassifyConversion(parameterSymbol.Type, type).IsImplicit;
    }

    public static bool IsHttpContext(this IParameterSymbol parameter)
        => parameter.Type.ToDisplayString() == WellKnownTypes.HttpContext;

    public static bool IsHttpRequest(this IParameterSymbol parameter)
        => parameter.Type.ToDisplayString() == WellKnownTypes.HttpRequest;

    public static bool IsHttpResponse(this IParameterSymbol parameter)
        => parameter.Type.ToDisplayString() == WellKnownTypes.HttpResponse;

    public static bool IsSetState(this IParameterSymbol parameter, [NotNullWhen(true)] out string? stateTypeName)
    {
        if (parameter.Type is INamedTypeSymbol namedTypeSymbol
            && namedTypeSymbol is { IsGenericType: true, TypeArguments.Length: 1 }
            && namedTypeSymbol.Name == "SetState"
            && namedTypeSymbol.ContainingNamespace.ToDisplayString() == "HotChocolate")
        {
            stateTypeName = namedTypeSymbol.TypeArguments[0].ToDisplayString();
            return true;
        }

        stateTypeName = null;
        return false;
    }

    public static bool IsSetState(this IParameterSymbol parameter)
        => parameter.Type is INamedTypeSymbol namedTypeSymbol
            && namedTypeSymbol is { IsGenericType: true, TypeArguments.Length: 1 }
            && namedTypeSymbol.Name == "SetState"
            && namedTypeSymbol.ContainingNamespace.ToDisplayString() == "HotChocolate";

    public static bool IsQueryContext(this IParameterSymbol parameter)
        => parameter.Type is INamedTypeSymbol namedTypeSymbol
            && namedTypeSymbol is { IsGenericType: true, TypeArguments.Length: 1 }
            && namedTypeSymbol.ToDisplayString().StartsWith(WellKnownTypes.QueryContextGeneric);

    public static bool IsPagingArguments(this IParameterSymbol parameter)
        => parameter.Type is INamedTypeSymbol namedTypeSymbol
            && namedTypeSymbol.ToDisplayString().StartsWith(WellKnownTypes.PagingArguments);

    public static bool IsSelection(this IParameterSymbol parameter)
        => parameter.Type.ToDisplayString() == WellKnownTypes.ISelection;

    public static bool IsOptional(this ITypeSymbol type, [NotNullWhen(true)] out ITypeSymbol? innerType)
    {
        if (type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } namedType
            && namedType.ToDisplayString().StartsWith(WellKnownTypes.OptionalGeneric, StringComparison.Ordinal))
        {
            innerType = namedType.TypeArguments[0];
            return true;
        }

        innerType = null;
        return false;
    }

    public static bool IsIsSelected(this IParameterSymbol parameter)
    {
        foreach (var attribute in parameter.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() == WellKnownAttributes.IsSelectedAttribute)
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsGlobalState(
        this IParameterSymbol parameter,
        Compilation compilation,
        [NotNullWhen(true)] out string? key)
        => parameter.TryGetStateKey("HotChocolate.GlobalStateAttribute", compilation, out key);

    public static bool IsScopedState(
        this IParameterSymbol parameter,
        Compilation compilation,
        [NotNullWhen(true)] out string? key)
        => parameter.TryGetStateKey("HotChocolate.ScopedStateAttribute", compilation, out key);

    public static bool IsLocalState(
        this IParameterSymbol parameter,
        Compilation compilation,
        [NotNullWhen(true)] out string? key)
        => parameter.TryGetStateKey("HotChocolate.LocalStateAttribute", compilation, out key);

    public static bool IsEventMessage(
        this IParameterSymbol parameter)
    {
        foreach (var attributeData in parameter.GetAttributes())
        {
            if (attributeData.AttributeClass?.ToDisplayString() == WellKnownAttributes.EventMessageAttribute)
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsService(
        this IParameterSymbol parameter,
        out string? key)
    {
        key = null;

        foreach (var attributeData in parameter.GetAttributes())
        {
            if (attributeData.AttributeClass?.ToDisplayString() == WellKnownAttributes.ServiceAttribute)
            {
                if (attributeData.ConstructorArguments.Length == 1)
                {
                    var serviceKey = attributeData.ConstructorArguments[0];
                    key = serviceKey.IsNull
                        ? null
                        : CSharpLiteralFormatter.FormatTypedConstant(serviceKey);
                    return true;
                }

                foreach (var namedArg in attributeData.NamedArguments)
                {
                    if (namedArg is { Key: "Key", Value.Value: string namedKeyValue })
                    {
                        key = namedKeyValue;
                        return true;
                    }
                }

                key = null;
                return true;
            }
        }

        return false;
    }

    public static ServiceAttributeInfo GetServiceAttributeInfo(
        this IParameterSymbol parameter,
        Compilation compilation)
    {
        var hasServiceAttribute = false;
        TypedConstant? serviceKey = null;
        SourceDerivedServiceKey? sourceDerivedServiceKey = null;
        var isServiceKeyUndeterminable = false;
        var hasFromKeyedServicesAttribute = false;
        TypedConstant? fromKeyedServicesKey = null;

        foreach (var attributeData in parameter.GetAttributes())
        {
            if (attributeData.AttributeClass.IsOrInheritsFrom(WellKnownAttributes.ServiceAttribute))
            {
                hasServiceAttribute = true;

                if (attributeData.AttributeClass?.ToDisplayString() == WellKnownAttributes.ServiceAttribute)
                {
                    serviceKey = GetAttributeKey(attributeData);
                }
                else
                {
                    var extraction = attributeData.GetDerivedServiceKey(compilation, out sourceDerivedServiceKey);
                    isServiceKeyUndeterminable = extraction == ServiceKeyExtractionResult.Undeterminable;
                }
            }

            if (attributeData.AttributeClass?.ToDisplayString() == WellKnownAttributes.FromKeyedServicesAttribute)
            {
                hasFromKeyedServicesAttribute = true;
                fromKeyedServicesKey = GetAttributeKey(attributeData);
            }
        }

        return new ServiceAttributeInfo(
            hasServiceAttribute,
            serviceKey,
            sourceDerivedServiceKey?.Value,
            sourceDerivedServiceKey?.Type,
            isServiceKeyUndeterminable,
            hasFromKeyedServicesAttribute,
            fromKeyedServicesKey);
    }

    private static TypedConstant? GetAttributeKey(AttributeData attributeData)
        => attributeData.ConstructorArguments.Length == 1
            ? attributeData.ConstructorArguments[0]
            : null;

    internal static ServiceKeyExtractionResult GetDerivedServiceKey(
        this AttributeData attributeData,
        Compilation compilation,
        out SourceDerivedServiceKey? key)
    {
        key = null;

        if (attributeData.AttributeConstructor is null)
        {
            return ServiceKeyExtractionResult.Undeterminable;
        }

        return TryGetDerivedServiceKey(
            attributeData.AttributeConstructor,
            compilation,
            CreateInitialParameterValues(attributeData),
            ImmutableHashSet<IMethodSymbol>.Empty.WithComparer(SymbolEqualityComparer.Default),
            out key);
    }

    private static ServiceKeyExtractionResult TryGetDerivedServiceKey(
        IMethodSymbol constructor,
        Compilation compilation,
        ImmutableDictionary<IParameterSymbol, object?> arguments,
        ImmutableHashSet<IMethodSymbol> visited,
        out SourceDerivedServiceKey? key)
    {
        key = null;

        if (visited.Contains(constructor))
        {
            return ServiceKeyExtractionResult.Undeterminable;
        }

        if (!TryGetConstructorInvocation(constructor, compilation, out var invocation))
        {
            if (!TryGetImplicitSourceBaseConstructor(
                constructor,
                compilation,
                out var baseConstructor,
                out var implicitArguments))
            {
                return ServiceKeyExtractionResult.Undeterminable;
            }

            if (baseConstructor.ContainingType.ToDisplayString() == WellKnownAttributes.ServiceAttribute)
            {
                if (baseConstructor.Parameters.Length == 0)
                {
                    return ServiceKeyExtractionResult.NoKey;
                }

                if (baseConstructor.Parameters.Length == 1
                    && implicitArguments.TryGetValue(baseConstructor.Parameters[0], out var value))
                {
                    key = value is null
                        ? null
                        : new SourceDerivedServiceKey(value, baseConstructor.Parameters[0].Type);
                    return value is null
                        ? ServiceKeyExtractionResult.NoKey
                        : ServiceKeyExtractionResult.Key;
                }

                return ServiceKeyExtractionResult.Undeterminable;
            }

            return TryGetDerivedServiceKey(
                baseConstructor,
                compilation,
                implicitArguments,
                visited.Add(constructor),
                out key);
        }

        if (!TryCreateParameterValues(invocation, compilation, arguments, out var nextArguments))
        {
            return ServiceKeyExtractionResult.Undeterminable;
        }

        if (invocation.TargetMethod.ContainingType.ToDisplayString() == WellKnownAttributes.ServiceAttribute)
        {
            if (invocation.TargetMethod.Parameters.Length == 0)
            {
                return ServiceKeyExtractionResult.NoKey;
            }

            if (invocation.TargetMethod.Parameters.Length == 1
                && invocation.Arguments.FirstOrDefault(t => SymbolEqualityComparer.Default.Equals(
                    t.Parameter,
                    invocation.TargetMethod.Parameters[0])) is { } sourceArgument)
            {
                var semanticModel = compilation.GetSemanticModel(sourceArgument.Value.Syntax.SyntaxTree);
                if (semanticModel.GetConstantValue(sourceArgument.Value.Syntax) is { HasValue: true } constantValue)
                {
                    key = constantValue.Value is null
                        ? null
                        : new SourceDerivedServiceKey(
                            constantValue.Value,
                            semanticModel.GetTypeInfo(sourceArgument.Value.Syntax).Type);
                    return key is null
                        ? ServiceKeyExtractionResult.NoKey
                        : ServiceKeyExtractionResult.Key;
                }
            }
            if (invocation.TargetMethod.Parameters.Length != 1
                || invocation.Arguments.FirstOrDefault(t => SymbolEqualityComparer.Default.Equals(
                    t.Parameter,
                    invocation.TargetMethod.Parameters[0])) is not { } argument
                || !TryGetKnownValue(
                    argument.Value,
                    arguments,
                    compilation,
                    out var value,
                    out var type))
            {
                return ServiceKeyExtractionResult.Undeterminable;
            }

            key = value is null ? null : new SourceDerivedServiceKey(value, type);
            return value is null
                ? ServiceKeyExtractionResult.NoKey
                : ServiceKeyExtractionResult.Key;
        }

        return TryGetDerivedServiceKey(
            invocation.TargetMethod,
            compilation,
            nextArguments,
            visited.Add(constructor),
            out key);
    }

    private static ImmutableDictionary<IParameterSymbol, object?> CreateInitialParameterValues(
        AttributeData attributeData)
    {
        var arguments = ImmutableDictionary.CreateBuilder<IParameterSymbol, object?>(SymbolEqualityComparer.Default);
        var constructor = attributeData.AttributeConstructor;

        if (constructor is null)
        {
            return arguments.ToImmutable();
        }

        for (var i = 0; i < constructor.Parameters.Length; i++)
        {
            var parameter = constructor.Parameters[i];

            if (i < attributeData.ConstructorArguments.Length
                && TryGetTypedConstantValue(attributeData.ConstructorArguments[i], out var value))
            {
                arguments.Add(parameter, value);
            }
            else if (parameter.HasExplicitDefaultValue)
            {
                arguments.Add(parameter, parameter.ExplicitDefaultValue);
            }
        }

        return arguments.ToImmutable();
    }

    private static bool TryGetConstructorInvocation(
        IMethodSymbol constructor,
        Compilation compilation,
        [NotNullWhen(true)] out IInvocationOperation? invocation)
    {
        foreach (var syntaxReference in constructor.DeclaringSyntaxReferences)
        {
            var syntax = syntaxReference.GetSyntax();
            var semanticModel = compilation.GetSemanticModel(syntax.SyntaxTree);

            if (syntax is ConstructorDeclarationSyntax { Initializer: { } initializer }
                && semanticModel.GetOperation(initializer) is IInvocationOperation initializerInvocation)
            {
                invocation = initializerInvocation;
                return true;
            }

            if (syntax is TypeDeclarationSyntax { BaseList: { } baseList })
            {
                foreach (var baseType in baseList.Types)
                {
                    if (semanticModel.GetOperation(baseType) is IInvocationOperation baseInvocation)
                    {
                        invocation = baseInvocation;
                        return true;
                    }
                }
            }

            if (semanticModel.GetOperation(syntax) is IConstructorBodyOperation
                {
                    Initializer: IInvocationOperation implicitInvocation
                })
            {
                invocation = implicitInvocation;
                return true;
            }
        }

        invocation = null;
        return false;
    }

    private static bool TryGetImplicitSourceBaseConstructor(
        IMethodSymbol constructor,
        Compilation compilation,
        [NotNullWhen(true)] out IMethodSymbol? baseConstructor,
        out ImmutableDictionary<IParameterSymbol, object?> arguments)
    {
        baseConstructor = null;
        arguments = default!;

        if (constructor.ContainingType.DeclaringSyntaxReferences.Length == 0)
        {
            return false;
        }

        foreach (var syntaxReference in constructor.ContainingType.DeclaringSyntaxReferences)
        {
            if (syntaxReference.GetSyntax() is TypeDeclarationSyntax { BaseList: { } baseList }
                && baseList.Types.Any(t => t.ChildNodes().OfType<ArgumentListSyntax>().Any()))
            {
                return false;
            }
        }

        var baseType = constructor.ContainingType.BaseType;

        if (baseType is null)
        {
            return false;
        }

        var candidates = baseType.InstanceConstructors
            .Where(t => compilation.IsSymbolAccessibleWithin(t, constructor.ContainingType))
            .Where(t => t.Parameters.All(p => p.IsOptional || p.IsParams))
            .ToImmutableArray();

        if (candidates.Length == 0)
        {
            return false;
        }

        var normalFormCandidates = candidates
            .Where(t => t.Parameters.All(p => p.IsOptional && !p.IsParams))
            .ToImmutableArray();
        var applicableCandidates = normalFormCandidates.Length > 0
            ? normalFormCandidates
            : candidates;

        if (applicableCandidates.Length != 1)
        {
            return false;
        }

        baseConstructor = applicableCandidates[0];
        return TryCreateOmittedParameterValues(baseConstructor, out arguments);
    }

    private static bool TryCreateParameterValues(
        IInvocationOperation invocation,
        Compilation compilation,
        ImmutableDictionary<IParameterSymbol, object?> sourceArguments,
        out ImmutableDictionary<IParameterSymbol, object?> targetArguments)
    {
        var values = ImmutableDictionary.CreateBuilder<IParameterSymbol, object?>(SymbolEqualityComparer.Default);

        foreach (var parameter in invocation.TargetMethod.Parameters)
        {
            var argument = invocation.Arguments.FirstOrDefault(t =>
                SymbolEqualityComparer.Default.Equals(t.Parameter, parameter));

            if (argument is not null)
            {
                if (!TryGetKnownValue(argument.Value, sourceArguments, compilation, out var value, out _))
                {
                    targetArguments = default!;
                    return false;
                }

                values.Add(parameter, value);
            }
            else if (parameter.HasExplicitDefaultValue)
            {
                values.Add(parameter, parameter.ExplicitDefaultValue);
            }
            else if (parameter.IsParams)
            {
                values.Add(parameter, Array.Empty<object?>());
            }
            else
            {
                targetArguments = default!;
                return false;
            }
        }

        targetArguments = values.ToImmutable();
        return true;
    }

    private static bool TryCreateOmittedParameterValues(
        IMethodSymbol constructor,
        out ImmutableDictionary<IParameterSymbol, object?> arguments)
    {
        var values = ImmutableDictionary.CreateBuilder<IParameterSymbol, object?>(SymbolEqualityComparer.Default);

        foreach (var parameter in constructor.Parameters)
        {
            if (parameter.HasExplicitDefaultValue)
            {
                values.Add(parameter, parameter.ExplicitDefaultValue);
            }
            else if (parameter.IsParams)
            {
                values.Add(parameter, Array.Empty<object?>());
            }
            else
            {
                arguments = default!;
                return false;
            }
        }

        arguments = values.ToImmutable();
        return true;
    }

    private static bool TryGetKnownValue(
        IOperation operation,
        ImmutableDictionary<IParameterSymbol, object?> arguments,
        Compilation compilation,
        out object? value,
        out ITypeSymbol? type)
    {
        type = null;

        while (operation is IConversionOperation conversion)
        {
            if (conversion.ConstantValue.HasValue)
            {
                value = conversion.ConstantValue.Value;
                type = conversion.IsImplicit ? conversion.Operand.Type : conversion.Type;
                return true;
            }

            if (!conversion.IsImplicit)
            {
                type = conversion.Type;
            }

            operation = conversion.Operand;
        }

        if (operation is IParameterReferenceOperation parameterReference
            && arguments.TryGetValue(parameterReference.Parameter, out value))
        {
            type ??= parameterReference.Type;
            return true;
        }

        if (operation.ConstantValue.HasValue)
        {
            value = operation.ConstantValue.Value;
            type ??= operation.Type;
            return true;
        }

        value = null;
        var constantValue = compilation.GetSemanticModel(operation.Syntax.SyntaxTree)
            .GetConstantValue(operation.Syntax);
        if (constantValue.HasValue)
        {
            value = constantValue.Value;
            type ??= compilation.GetSemanticModel(operation.Syntax.SyntaxTree)
                .GetTypeInfo(operation.Syntax).Type;
            return true;
        }
        return false;
    }

    private static bool TryGetTypedConstantValue(TypedConstant constant, out object? value)
    {
        if (constant.Kind is TypedConstantKind.Error or TypedConstantKind.Array)
        {
            value = null;
            return false;
        }

        value = constant.Value;
        return true;
    }

    internal enum ServiceKeyExtractionResult
    {
        NoKey,
        Key,
        Undeterminable
    }

    private static bool TryGetStateKey(
        this IParameterSymbol parameter,
        string stateAttributeType,
        Compilation compilation,
        [NotNullWhen(true)] out string? key)
    {
        key = null;

        foreach (var attributeData in parameter.GetAttributes())
        {
            if (!IsOrInheritsFrom(attributeData.AttributeClass, stateAttributeType))
            {
                continue;
            }

            if (TryGetStateKeyFromAttributeUsage(attributeData, out key)
                || TryGetStateKeyFromAttributeDeclaration(attributeData, compilation, out key))
            {
                return true;
            }

            key = parameter.Name;
            return true;
        }

        return false;
    }

    private static bool TryGetStateKeyFromAttributeUsage(
        AttributeData attributeData,
        [NotNullWhen(true)] out string? key)
    {
        key = null;

        if (attributeData.ConstructorArguments.Length == 1
            && attributeData.ConstructorArguments[0].Kind == TypedConstantKind.Primitive
            && attributeData.ConstructorArguments[0].Value is string keyValue)
        {
            key = keyValue;
            return true;
        }

        foreach (var namedArg in attributeData.NamedArguments)
        {
            if (namedArg is { Key: "Key", Value.Value: string namedKeyValue })
            {
                key = namedKeyValue;
                return true;
            }
        }

        return false;
    }

    private static bool TryGetStateKeyFromAttributeDeclaration(
        AttributeData attributeData,
        Compilation compilation,
        [NotNullWhen(true)] out string? key)
    {
        key = null;

        var constructor = attributeData.AttributeConstructor;
        if (constructor is not null
            && TryGetStateKeyFromConstructorDeclaration(constructor, compilation, out key))
        {
            return true;
        }

        var attributeType = attributeData.AttributeClass;
        if (attributeType is null)
        {
            return false;
        }

        foreach (var syntaxReference in attributeType.DeclaringSyntaxReferences)
        {
            if (syntaxReference.GetSyntax() is TypeDeclarationSyntax declaration
                && TryGetStateKeyFromPrimaryConstructorBaseCall(declaration, compilation, out key))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetStateKeyFromConstructorDeclaration(
        IMethodSymbol constructor,
        Compilation compilation,
        [NotNullWhen(true)] out string? key)
    {
        key = null;

        foreach (var syntaxReference in constructor.DeclaringSyntaxReferences)
        {
            if (syntaxReference.GetSyntax() is ConstructorDeclarationSyntax declaration
                && declaration.Initializer is
                {
                    RawKind: (int)SyntaxKind.BaseConstructorInitializer,
                    ArgumentList: { } argumentList
                }
                && TryGetConstantStringFromArgumentList(
                    argumentList,
                    declaration.SyntaxTree,
                    compilation,
                    out key))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetStateKeyFromPrimaryConstructorBaseCall(
        TypeDeclarationSyntax declaration,
        Compilation compilation,
        [NotNullWhen(true)] out string? key)
    {
        key = null;

        if (declaration.BaseList is null)
        {
            return false;
        }

        foreach (var baseType in declaration.BaseList.Types)
        {
            var argumentList = baseType.ChildNodes().OfType<ArgumentListSyntax>().FirstOrDefault();
            if (argumentList is null)
            {
                continue;
            }

            if (TryGetConstantStringFromArgumentList(
                argumentList,
                declaration.SyntaxTree,
                compilation,
                out key))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetConstantStringFromArgumentList(
        ArgumentListSyntax argumentList,
        SyntaxTree syntaxTree,
        Compilation compilation,
        [NotNullWhen(true)] out string? key)
    {
        key = null;

        if (argumentList.Arguments.Count != 1)
        {
            return false;
        }

        var model = compilation.GetSemanticModel(syntaxTree);
        var constantValue = model.GetConstantValue(argumentList.Arguments[0].Expression);

        if (constantValue is { HasValue: true, Value: string keyValue })
        {
            key = keyValue;
            return true;
        }

        return false;
    }

    public static bool IsArgument(
        this IParameterSymbol parameter,
        out string? key)
    {
        key = null;

        foreach (var attributeData in parameter.GetAttributes())
        {
            if (attributeData.AttributeClass?.ToDisplayString() == WellKnownAttributes.ArgumentAttribute)
            {
                if (attributeData.ConstructorArguments.Length == 1
                    && attributeData.ConstructorArguments[0].Kind == TypedConstantKind.Primitive
                    && attributeData.ConstructorArguments[0].Value is string keyValue)
                {
                    key = keyValue;
                    return true;
                }

                foreach (var namedArg in attributeData.NamedArguments)
                {
                    if (namedArg is { Key: "Name", Value.Value: string namedKeyValue })
                    {
                        key = namedKeyValue;
                        return true;
                    }
                }

                key = null;
                return true;
            }
        }

        return false;
    }

    public static bool IsNonNullable(this IParameterSymbol parameter)
    {
        if (parameter.Type.NullableAnnotation != NullableAnnotation.NotAnnotated)
        {
            return false;
        }

        if (parameter.Type is INamedTypeSymbol namedTypeSymbol
            && namedTypeSymbol.ConstructedFrom.SpecialType == SpecialType.System_Nullable_T)
        {
            return false;
        }

        return true;
    }

    public static ResolverResultKind GetResultKind(this IMethodSymbol method)
    {
        const string task = $"{WellKnownTypes.Task}<";
        const string valueTask = $"{WellKnownTypes.ValueTask}<";
        const string taskEnumerable = $"{WellKnownTypes.Task}<{WellKnownTypes.AsyncEnumerable}<";
        const string valueTaskEnumerable = $"{WellKnownTypes.ValueTask}<{WellKnownTypes.AsyncEnumerable}<";

        if (method.ReturnsVoid || method.ReturnsByRef || method.ReturnsByRefReadonly)
        {
            return ResolverResultKind.Invalid;
        }

        var returnType = method.ReturnType.ToDisplayString();

        if (returnType.Equals(WellKnownTypes.Task) || returnType.Equals(WellKnownTypes.ValueTask))
        {
            return ResolverResultKind.Invalid;
        }

        if (returnType.StartsWith(task) || returnType.StartsWith(valueTask))
        {
            if (returnType.StartsWith(taskEnumerable) || returnType.StartsWith(valueTaskEnumerable))
            {
                return ResolverResultKind.TaskAsyncEnumerable;
            }

            return ResolverResultKind.Task;
        }

        if (returnType.StartsWith(WellKnownTypes.Executable))
        {
            return ResolverResultKind.Executable;
        }

        if (returnType.StartsWith(WellKnownTypes.Queryable))
        {
            return ResolverResultKind.Queryable;
        }

        if (returnType.StartsWith(WellKnownTypes.AsyncEnumerable))
        {
            return ResolverResultKind.AsyncEnumerable;
        }

        return ResolverResultKind.Pure;
    }

    public static bool IsListType(this ISymbol member, [NotNullWhen(true)] out string? elementType)
    {
        if (member is IMethodSymbol methodSymbol)
        {
            return methodSymbol.ReturnType.IsListType(out elementType);
        }

        if (member is IPropertySymbol propertySymbol)
        {
            return propertySymbol.Type.IsListType(out elementType);
        }

        elementType = null;
        return false;
    }

    public static bool IsListType(this ITypeSymbol typeSymbol, [NotNullWhen(true)] out string? elementType)
    {
        typeSymbol = UnwrapWrapperTypes(typeSymbol);

        if (typeSymbol is INamedTypeSymbol { IsGenericType: true } namedTypeSymbol)
        {
            var typeDefinition = namedTypeSymbol.ConstructUnboundGenericType().ToDisplayString();

            if (WellKnownTypes.SupportedListInterfaces.Contains(typeDefinition))
            {
                elementType = namedTypeSymbol.TypeArguments[0].ToFullyQualified();
                return true;
            }

            if (typeDefinition.Equals(WellKnownTypes.EnumerableDefinition, StringComparison.Ordinal))
            {
                elementType = namedTypeSymbol.TypeArguments[0].ToFullyQualified();
                return true;
            }

            foreach (var interfaceType in namedTypeSymbol.AllInterfaces)
            {
                if (interfaceType.IsGenericType)
                {
                    var interfaceTypeDefinition = interfaceType.ConstructUnboundGenericType().ToDisplayString();
                    if (WellKnownTypes.SupportedListInterfaces.Contains(interfaceTypeDefinition))
                    {
                        elementType = interfaceType.TypeArguments[0].ToFullyQualified();
                        return true;
                    }
                }
            }
        }

        elementType = null;
        return false;
    }

    private static ITypeSymbol UnwrapWrapperTypes(ITypeSymbol typeSymbol)
    {
        while (typeSymbol is INamedTypeSymbol { IsGenericType: true } namedTypeSymbol)
        {
            var typeDefinition = namedTypeSymbol.ConstructUnboundGenericType().ToDisplayString();
            if (WellKnownTypes.TaskWrapper.Contains(typeDefinition))
            {
                typeSymbol = namedTypeSymbol.TypeArguments[0];
            }
            else
            {
                break;
            }
        }

        return typeSymbol;
    }

    public static bool HasPostProcessorAttribute(this ISymbol member)
    {
        foreach (var attributeData in member.GetAttributes())
        {
            if (IsPostProcessorAttribute(attributeData.AttributeClass))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPostProcessorAttribute(INamedTypeSymbol? attributeClass)
    {
        if (attributeClass == null)
        {
            return false;
        }

        while (attributeClass != null)
        {
            var typeName = attributeClass.ToDisplayString();
            if (typeName.Equals("HotChocolate.Types.UsePagingAttribute")
                || typeName.Equals("HotChocolate.Types.UseOffsetPagingAttribute"))
            {
                return true;
            }

            if (attributeClass.IsGenericType)
            {
                var typeDefinition = attributeClass.ConstructUnboundGenericType().ToDisplayString();
                if (typeDefinition == "HotChocolate.Types.UseResolverResultPostProcessorAttribute<>")
                {
                    return true;
                }
            }

            attributeClass = attributeClass.BaseType;
        }

        return false;
    }

    public static bool IsOrInheritsFrom(this ITypeSymbol? attributeClass, params string[] fullTypeName)
    {
        var current = attributeClass;

        while (current != null)
        {
            foreach (var typeName in fullTypeName)
            {
                if (current.ToDisplayString() == typeName)
                {
                    return true;
                }
            }

            current = current.BaseType;
        }

        return false;
    }

    public static bool IsOrInheritsFrom(this ITypeSymbol? attributeClass, string fullTypeName)
    {
        var current = attributeClass;

        while (current != null)
        {
            if (current.ToDisplayString() == fullTypeName)
            {
                return true;
            }

            current = current.BaseType;
        }

        return false;
    }

    public static ITypeSymbol? GetReturnType(this ISymbol member)
    {
        ITypeSymbol? returnType;

        switch (member)
        {
            case IMethodSymbol method:
                returnType = method.ReturnType;
                break;

            case IPropertySymbol property:
                returnType = property.Type;
                break;

            case IParameterSymbol parameter:
                returnType = parameter.Type;
                break;

            default:
                return null;
        }

        if (returnType is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } namedType)
        {
            var originalDefinition = namedType.ConstructedFrom;

            if (originalDefinition.ContainingNamespace.ToDisplayString() == "System.Threading.Tasks"
                && originalDefinition.Name is "ValueTask" or "Task")
            {
                return namedType.TypeArguments[0];
            }
        }

        return returnType;
    }

    /// <summary>
    /// Determines whether the method returns a type that is marked with <c>Foam.StepAttribute</c>,
    /// directly or as the result of a <c>Task&lt;T&gt;</c> or <c>ValueTask&lt;T&gt;</c>.
    /// </summary>
    public static bool ReturnsStep(this IMethodSymbol method)
    {
        foreach (var attribute in method.GetReturnType()!.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() == WellKnownAttributes.StepAttribute)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Determines whether the same resolvers return a step in both lists.
    /// </summary>
    public static bool HasSameStepResolvers(
        this ImmutableArray<Resolver> resolvers,
        ImmutableArray<Resolver> other)
        => resolvers.Where(t => t.ReturnsStep).Select(t => t.Member.Name)
            .SequenceEqual(other.Where(t => t.ReturnsStep).Select(t => t.Member.Name));

    public static bool IsConnectionType(this INamedTypeSymbol typeSymbol, Compilation compilation)
    {
        var connectionInterface = compilation.GetTypeByMetadataName("HotChocolate.Types.Pagination.IConnection`1");

        if (connectionInterface == null)
        {
            return false;
        }

        return typeSymbol.AllInterfaces.Any(
            s => SymbolEqualityComparer.Default.Equals(s.OriginalDefinition, connectionInterface));
    }

    /// <summary>
    /// Determines if the method is an accessor (e.g., get_Property, set_Property).
    /// </summary>
    public static bool IsPropertyOrEventAccessor(this IMethodSymbol method)
    {
        return method.MethodKind == MethodKind.PropertyGet
            || method.MethodKind == MethodKind.PropertySet
            || method.MethodKind == MethodKind.EventAdd
            || method.MethodKind == MethodKind.EventRemove
            || method.MethodKind == MethodKind.EventRaise;
    }

    /// <summary>
    /// Determines if the method is an operator overload (e.g., op_Addition).
    /// </summary>
    public static bool IsOperator(this IMethodSymbol method)
    {
        return method.MethodKind == MethodKind.UserDefinedOperator
            || method.MethodKind == MethodKind.Conversion;
    }

    public static bool IsConstructor(this IMethodSymbol method)
    {
        return method.MethodKind == MethodKind.Constructor
            || method.MethodKind == MethodKind.SharedConstructor;
    }

    public static bool IsSpecialMethod(this IMethodSymbol method)
    {
        return method.MethodKind == MethodKind.Destructor
            || method.MethodKind == MethodKind.LocalFunction
            || method.MethodKind == MethodKind.AnonymousFunction
            || method.MethodKind == MethodKind.DelegateInvoke;
    }

    public static bool IsCompilerGenerated(this IMethodSymbol method)
        => method
            .GetAttributes()
            .Any(attr => attr.AttributeClass?.ToDisplayString()
                == "System.Runtime.CompilerServices.CompilerGeneratedAttribute");

    public static IEnumerable<ISymbol> AllPublicInstanceMembers(this ITypeSymbol type)
    {
        var processed = PooledObjects.GetStringSet();
        var current = type;

        while (current is not null && current.SpecialType != SpecialType.System_Object)
        {
            foreach (var member in current.GetMembers())
            {
                if (member.DeclaredAccessibility == Accessibility.Public
                    && member.Kind is SymbolKind.Property or SymbolKind.Method
                    && !member.IsStatic
                    && !member.IsIgnored()
                    && processed.Add(member.Name))
                {
                    yield return member;
                }
            }

            current = current.BaseType;
        }

        processed.Clear();
        PooledObjects.Return(processed);
    }

    public static DirectiveScope GetShareableScope(this ImmutableArray<AttributeData> attributes)
    {
        foreach (var attribute in attributes)
        {
            if (attribute.AttributeClass.IsOrInheritsFrom(WellKnownAttributes.ShareableAttribute))
            {
                var isScoped = attribute.ConstructorArguments.Length > 0
                    && attribute.ConstructorArguments[0].Value is true;
                return isScoped ? DirectiveScope.Field : DirectiveScope.Type;
            }
        }

        return DirectiveScope.None;
    }

    public static bool IsNodeResolver(this ImmutableArray<AttributeData> attributes)
    {
        foreach (var attribute in attributes)
        {
            if (attribute.AttributeClass.IsOrInheritsFrom(WellKnownAttributes.NodeResolverAttribute))
            {
                return true;
            }
        }

        return false;
    }

    public static DirectiveScope GetInaccessibleScope(this ImmutableArray<AttributeData> attributes)
    {
        foreach (var attribute in attributes)
        {
            if (attribute.AttributeClass.IsOrInheritsFrom(WellKnownAttributes.InaccessibleAttribute))
            {
                var isScoped = attribute.ConstructorArguments.Length > 0
                    && attribute.ConstructorArguments[0].Value is true;
                return isScoped ? DirectiveScope.Field : DirectiveScope.Type;
            }
        }

        return DirectiveScope.None;
    }

    public static ImmutableArray<AttributeData> GetUserAttributes(this ImmutableArray<AttributeData> attributes)
    {
        var mutated = attributes;

        foreach (var attribute in attributes)
        {
            if (attribute.AttributeClass.IsOrInheritsFrom(WellKnownAttributes.ShareableAttribute)
                || attribute.AttributeClass.IsOrInheritsFrom(WellKnownAttributes.InaccessibleAttribute)
                || !attribute.AttributeClass.IsOrInheritsFrom(WellKnownAttributes.DescriptorAttribute))
            {
                mutated = mutated.Remove(attribute);
            }
        }

        return mutated;
    }

    private static Func<XDocument, string?> ExtractParameterDescriptionFunc(IParameterSymbol parameter) =>
        doc =>
            doc.Descendants("param")
                .FirstOrDefault(x => x.Attribute("name")?.Value == parameter.Name)
                ?.Value;

    private static Func<XDocument, string?> ExtractSummaryDescriptionFunc() =>
        doc => doc.Descendants("summary").FirstOrDefault()?.Value;
}
