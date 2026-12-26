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
                && !(eventStreams ??= FindEventStreams(methods, kind, types)).Contains(method.Name))
            {
                resolvers.Add(CreateResolver(compilation, method, step, kind, symbols, types));
            }
        }
        return new(resolvers);
    }

    /// <summary>
    /// Gets whether Hot Chocolate's source generator writes a field for the method.
    /// </summary>
    public static bool IsResolver(IMethodSymbol method, HotChocolateTypeSymbols types)
    {
        if (method.MethodKind != MethodKind.Ordinary || GetKind(method, types) is not { } kind)
        {
            return false;
        }

        ISymbol target =
            kind is HotChocolateResolverKind.QueryMethod or HotChocolateResolverKind.MutationMethod
                ? method
                : method.ContainingType;
        return !FindEventStreams(FindMethods(target), kind, types).Contains(method.Name);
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
        var value = ReadImportedValue(step, symbols, compilation);
        return new(
            kind,
            ns,
            name,
            configureMethod,
            step.GetStepIdentity(),
            GeneratedTypeNames.For(compilation).Format(step, runtime: true),
            value,
            value is null ? default : ReadImportedErrors(step, symbols, compilation),
            HasPostProcessor(method, types));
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
    {
        var type = method.ReturnType;
        if (type.IsTask())
        {
            type = ((INamedTypeSymbol)type).TypeArguments[0];
        }
        return type is INamedTypeSymbol step && step.HasAttribute(symbols.StepAttribute) ? step : null;
    }

    /// <summary>
    /// Gets how Hot Chocolate's source generator uses the method, or null when it writes no field for it.
    /// </summary>
    public static HotChocolateResolverKind? GetKind(IMethodSymbol method, HotChocolateTypeSymbols types)
    {
        var type = method.ContainingType;
        if (method.IsGenericMethod
            || type.IsGenericType
            || HasAttribute(method, types.Ignore)
            || HasAttribute(method, types.BatchResolver)
            || HasAttribute(method, types.Subscription)
            || HasAttribute(method, types.DataLoader))
        {
            return null;
        }

        // An operation method is no resolver of the class that contains it.
        var isQuery = HasAttribute(method, types.Query);
        if (isQuery || HasAttribute(method, types.Mutation))
        {
            return !method.IsStatic ? null
                : isQuery ? HotChocolateResolverKind.QueryMethod
                : HotChocolateResolverKind.MutationMethod;
        }

        if (!IsVisible(method, types) || !IsPartialClass(type))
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

    private static bool IsVisible(IMethodSymbol method, HotChocolateTypeSymbols types)
        => method.DeclaredAccessibility switch
        {
            Accessibility.Public => true,
            Accessibility.Internal or Accessibility.ProtectedOrInternal or Accessibility.ProtectedAndInternal =>
                types.IncludesInternalMembers,
            _ => false
        };

    private static bool IsPartialClass(INamedTypeSymbol type)
        => type is { ContainingType: null, IsFileLocal: false }
        && type.DeclaringSyntaxReferences.Any(static reference =>
            reference.GetSyntax() is ClassDeclarationSyntax syntax
            && syntax.Modifiers.Any(SyntaxKind.PartialKeyword)
        );

    // The generated interface of a step in the same project is not in the input compilation.
    private static string? ReadImportedValue(INamedTypeSymbol step, KnownTypeSymbols symbols, Compilation compilation)
        => SymbolEqualityComparer.Default.Equals(step.ContainingAssembly, compilation.Assembly)
            || step.AllInterfaces.FirstOrDefault(item => item.IsDefinition(symbols.Step)) is not { } contract
                ? null
                : GeneratedTypeNames.For(compilation).Format(contract.TypeArguments[0]);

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
