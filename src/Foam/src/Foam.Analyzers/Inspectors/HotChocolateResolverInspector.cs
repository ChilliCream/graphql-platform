using System.Runtime.CompilerServices;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Inspectors;

/// <summary>
/// Finds the resolvers of Hot Chocolate's source generator that return a step. The rules follow that generator: an
/// implementation of a partial method that it does not declare is a compiler error in the project of the user.
/// </summary>
internal static class HotChocolateResolverInspector
{
    private const string OperationTypeNamespace = "Microsoft.Extensions.DependencyInjection";

    /// <summary>
    /// Reads the resolvers of one kind that return a step.
    /// </summary>
    /// <param name="compilation">The compilation of <paramref name="target"/>.</param>
    /// <param name="target">The class or the method that has the attribute of the kind.</param>
    /// <param name="kind">The kind of the resolvers.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public static EquatableArray<HotChocolateResolverInfo> Read(
        Compilation compilation,
        ISymbol target,
        HotChocolateResolverKind kind,
        CancellationToken cancellationToken)
    {
        var symbols = KnownTypeSymbols.GetOrCreate(compilation);
        if (symbols.HotChocolate is not { } types)
        {
            return default;
        }

        var methods = FindMethods(target);
        HashSet<string>? eventStreams = null;
        var resolvers = new List<HotChocolateResolverInfo>();
        foreach (var method in methods)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FindStep(method, symbols) is { } step
                && GetKind(method, types) == kind
                && !(eventStreams ??= FindEventStreams(methods, kind, types)).Contains(method.Name)
                && !IsReplacedNodeResolver(method, methods, kind, types)
                && CanNameValue(step, symbols, compilation))
            {
                resolvers.Add(CreateResolver(compilation, method, step, kind, symbols, types));
            }
        }
        return new(resolvers);
    }

    /// <summary>
    /// Gets whether Hot Chocolate's source generator writes a field for the method or the property.
    /// </summary>
    public static bool IsResolver(ISymbol member, HotChocolateTypeSymbols types)
    {
        if (GetKind(member, types) is not { } kind)
        {
            return false;
        }

        if (member is not IMethodSymbol method)
        {
            return true;
        }

        ISymbol target =
            kind is HotChocolateResolverKind.QueryMethod or HotChocolateResolverKind.MutationMethod
                ? method
                : method.ContainingType;
        return method.MethodKind == MethodKind.Ordinary
            && !FindEventStreams(FindMethods(target), kind, types).Contains(method.Name);
    }

    /// <summary>
    /// Gets whether an attribute of the resolver can give the field its type and run the step. The attributes of Hot
    /// Chocolate that configure a field do not know steps.
    /// </summary>
    public static bool HasConfiguredField(ISymbol member, HotChocolateTypeSymbols types)
    {
        foreach (var attribute in member.GetAttributes())
        {
            for (var type = attribute.AttributeClass; type is not null; type = type.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(type, types.FieldType)
                    || SymbolEqualityComparer.Default.Equals(type, types.Descriptor)
                        && !attribute.AttributeClass!.ContainingAssembly.Name.StartsWith(
                            "HotChocolate",
                            StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static IMethodSymbol[] FindMethods(ISymbol target)
        => (target is INamedTypeSymbol type ? type.GetMembers() : [target])
            .OfType<IMethodSymbol>()
            .Where(static item => item.MethodKind == MethodKind.Ordinary)
            .ToArray();

    // A method that a resolver names in '[Subscribe(With = ...)]' returns the event stream and is no field itself.
    private static HashSet<string> FindEventStreams(
        IMethodSymbol[] methods,
        HotChocolateResolverKind kind,
        HotChocolateTypeSymbols types)
        => new(
            methods
                .Where(method => GetKind(method, types) == kind)
                .SelectMany(static method => method.GetAttributes())
                .Where(attribute => SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, types.Subscribe))
                .SelectMany(static attribute => attribute.NamedArguments)
                .Where(static argument => argument.Key == "With")
                .Select(static argument => argument.Value.Value)
                .OfType<string>(),
            StringComparer.Ordinal);

    public static bool IsReplacedNodeResolver(IMethodSymbol method, HotChocolateTypeSymbols types)
        => HasAttribute(method, types.NodeResolver)
        && GetKind(method, types) is HotChocolateResolverKind.ObjectType
        && IsReplacedNodeResolver(
            method,
            FindMethods(method.ContainingType),
            HotChocolateResolverKind.ObjectType,
            types);

    // An object type has one node resolver. Hot Chocolate's generator takes the last one and skips the others.
    private static bool IsReplacedNodeResolver(
        IMethodSymbol method,
        IMethodSymbol[] methods,
        HotChocolateResolverKind kind,
        HotChocolateTypeSymbols types)
        => kind == HotChocolateResolverKind.ObjectType
        && HasAttribute(method, types.NodeResolver)
        && !SymbolEqualityComparer.Default.Equals(
            method,
            methods.Last(item => HasAttribute(item, types.NodeResolver) && GetKind(item, types) == kind)
        );

    private static HotChocolateResolverInfo CreateResolver(
        Compilation compilation,
        IMethodSymbol method,
        INamedTypeSymbol step,
        HotChocolateResolverKind kind,
        KnownTypeSymbols symbols,
        HotChocolateTypeSymbols types)
    {
        var (ns, name, configureMethod) = kind switch
        {
            HotChocolateResolverKind.QueryMethod =>
                (OperationTypeNamespace, types.ModuleName + "QueryType", GetOperationMethodName(method)),
            HotChocolateResolverKind.MutationMethod =>
                (OperationTypeNamespace, types.ModuleName + "MutationType", GetOperationMethodName(method)),
            _ => (method.ContainingType.NamespaceName(), method.ContainingType.Name, "ConfigureField_" + method.Name)
        };
        var value = FindImportedValue(step, symbols, compilation) is { } type
            ? GeneratedTypeNames.For(compilation).Format(type)
            : null;
        return new(
            kind,
            ns,
            name,
            configureMethod,
            step.GetStepIdentity(),
            GeneratedTypeNames.For(compilation).Format(step, runtime: true),
            value,
            value is null ? default : ReadImportedErrors(step, symbols, compilation),
            HasPostProcessor: HasPostProcessor(method, types),
            HasMutationConventions: types.HasMutationConventions,
            IsNodeResolver: HasAttribute(method, types.NodeResolver),
            NeedsNullability: NeedsNullability(method, kind));
    }

    // With the feature 'nullablePublicOnly' the compiler writes nullable metadata only for members that other
    // assemblies can use, and generated code has none. Hot Chocolate's generator reads the source of a type member,
    // but at run time Hot Chocolate reads the metadata of an operation method.
    private static bool NeedsNullability(IMethodSymbol method, HotChocolateResolverKind kind)
        => method.DeclaringSyntaxReferences[0].SyntaxTree.Options.Features.ContainsKey("nullablePublicOnly")
        && (kind is not (HotChocolateResolverKind.QueryMethod or HotChocolateResolverKind.MutationMethod)
            || IsUsableOutside(method));

    private static bool IsUsableOutside(IMethodSymbol method)
    {
        for (ISymbol symbol = method; symbol is IMethodSymbol or INamedTypeSymbol; symbol = symbol.ContainingSymbol)
        {
            var isUsable = symbol.DeclaredAccessibility switch
            {
                Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal => true,
                Accessibility.Internal or Accessibility.ProtectedAndInternal =>
                    method.ContainingAssembly.GetAttributes().Any(static attribute =>
                        attribute.AttributeClass?.Name == nameof(InternalsVisibleToAttribute)),
                _ => false
            };
            if (!isUsable)
            {
                return false;
            }
        }
        return true;
    }

    // Follows SymbolExtensions.HasPostProcessorAttribute of Hot Chocolate's generator.
    private static bool HasPostProcessor(IMethodSymbol method, HotChocolateTypeSymbols types)
    {
        foreach (var attribute in method.GetAttributes())
        {
            for (var type = attribute.AttributeClass; type is not null; type = type.BaseType)
            {
                var definition = type.OriginalDefinition;
                if (SymbolEqualityComparer.Default.Equals(definition, types.UsePaging)
                    || SymbolEqualityComparer.Default.Equals(definition, types.UseOffsetPaging)
                    || SymbolEqualityComparer.Default.Equals(definition, types.UsePostProcessor))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Gets the step that the method returns, directly or in a <c>Task&lt;T&gt;</c> or <c>ValueTask&lt;T&gt;</c>.
    /// </summary>
    public static INamedTypeSymbol? FindStep(IMethodSymbol method, KnownTypeSymbols symbols)
        => GetReturnType(method) is INamedTypeSymbol step && step.HasAttribute(symbols.StepAttribute) ? step : null;

    /// <summary>
    /// Gets the type that the method or the property returns, or the <c>T</c> of a <c>Task&lt;T&gt;</c> or
    /// <c>ValueTask&lt;T&gt;</c>.
    /// </summary>
    public static ITypeSymbol GetReturnType(ISymbol member)
    {
        var type = member is IPropertySymbol property ? property.Type : ((IMethodSymbol)member).ReturnType;
        return type.IsTask() ? ((INamedTypeSymbol)type).TypeArguments[0] : type;
    }

    /// <summary>
    /// Gets how Hot Chocolate's source generator uses the member, or null when it writes no field for it.
    /// </summary>
    public static HotChocolateResolverKind? GetKind(ISymbol member, HotChocolateTypeSymbols types)
    {
        var type = member.ContainingType;
        if (member is IMethodSymbol { IsGenericMethod: true }
            || type.IsGenericType
            || HasAttribute(member, types.Ignore)
            || HasAttribute(member, types.BatchResolver)
            || HasAttribute(member, types.Subscription)
            || HasAttribute(member, types.DataLoader))
        {
            return null;
        }

        // An operation method is no resolver of the class that contains it.
        var isQuery = HasAttribute(member, types.Query);
        if (isQuery || HasAttribute(member, types.Mutation))
        {
            return !member.IsStatic ? null
                : isQuery ? HotChocolateResolverKind.QueryMethod
                : HotChocolateResolverKind.MutationMethod;
        }

        if (!IsVisible(member, types) || !IsPartialClass(type))
        {
            return null;
        }
        return HasAttribute(type, types.ObjectType) ? HotChocolateResolverKind.ObjectType
            : HasAttribute(type, types.QueryType) ? HotChocolateResolverKind.QueryType
            : HasAttribute(type, types.MutationType) ? HotChocolateResolverKind.MutationType
            : null;
    }

    private static bool HasAttribute(ISymbol symbol, INamedTypeSymbol? definition)
        => definition is not null
        && symbol
            .GetAttributes()
            .Any(attribute =>
                SymbolEqualityComparer.Default.Equals(attribute.AttributeClass?.OriginalDefinition, definition)
            );

    private static bool IsVisible(ISymbol member, HotChocolateTypeSymbols types)
        => member.DeclaredAccessibility switch
        {
            Accessibility.Public => true,
            Accessibility.Internal or Accessibility.ProtectedOrInternal or Accessibility.ProtectedAndInternal =>
                types.IncludesInternalMembers || HasAttribute(member, types.NodeResolver),
            _ => false
        };

    private static bool IsPartialClass(INamedTypeSymbol type)
        => type is { ContainingType: null, IsFileLocal: false }
        && type.DeclaringSyntaxReferences.Any(static reference =>
            reference.GetSyntax() is ClassDeclarationSyntax syntax
            && syntax.Modifiers.Any(SyntaxKind.PartialKeyword)
        );

    // The generated interface of a step in the same project is not in the input compilation.
    private static ITypeSymbol? FindImportedValue(
        INamedTypeSymbol step,
        KnownTypeSymbols symbols,
        Compilation compilation)
        => SymbolEqualityComparer.Default.Equals(step.ContainingAssembly, compilation.Assembly)
            ? null
            : step.AllInterfaces.FirstOrDefault(item => item.IsDefinition(symbols.Step))?.TypeArguments[0];

    /// <summary>
    /// Gets whether generated code can name the value of the step. The resolver compiles without that name, so Foam does
    /// not complete the field when the name does not compile.
    /// </summary>
    public static bool CanNameValue(INamedTypeSymbol step, KnownTypeSymbols symbols, Compilation compilation)
        => FindImportedValue(step, symbols, compilation) is { } value
            ? ImportedStepContracts.For(compilation).CanNameType(value) && value.FindUseError() is null
            : step
                .GetMembers("Execute")
                .OfType<IMethodSymbol>()
                .All(static method => method.ReturnType.FindUseError() is null);

    private static EquatableArray<ErrorTypeInfo> ReadImportedErrors(
        INamedTypeSymbol step,
        KnownTypeSymbols symbols,
        Compilation compilation)
        => step
            .GetAttributes()
            .FirstOrDefault(item => item.AttributeClass.IsDefinition(symbols.StepContractAttribute)) is { } contract
                ? ImportedStepContracts.For(compilation).ReadErrorTypes(contract)
                : default;

    // Follows OperationFieldFileBuilder.GetConfigureFieldName of Hot Chocolate's generator. The methods of all types
    // share one generated class, so the name contains the full name of the resolver: 'O.A_B' is 'O_A__B', 'O_.B' is
    // 'O___B' and 'O._B' is 'O_0__B'.
    private static string GetOperationMethodName(IMethodSymbol method)
        => "ConfigureField"
        + $".{method.ContainingType.ToDisplayString()}.{method.Name}"
            .Replace("@", "")
            .Replace("._", ".0_")
            .Replace("_", "__")
            .Replace('.', '_');
}
