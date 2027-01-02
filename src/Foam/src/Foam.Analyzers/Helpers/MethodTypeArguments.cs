using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Helpers;

/// <summary>
/// Applies a method construction to types read from its declaration without changing C#'s binding decisions.
/// </summary>
internal sealed class MethodTypeArguments(Compilation compilation, IMethodSymbol method)
{
    private MethodDeclarationSyntax? Declaration(CancellationToken cancellationToken)
        => method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken) as MethodDeclarationSyntax;

    public MethodTypeArguments? Rebind(SemanticModel model, int position, CancellationToken cancellationToken)
    {
        if (model.Compilation == compilation)
        {
            return this;
        }
        if (Declaration(cancellationToken) is not { } syntax
            || model.Compilation.GetSemanticModel(syntax.SyntaxTree).GetDeclaredSymbol(syntax, cancellationToken)
                is not IMethodSymbol definition)
        {
            return null;
        }
        var types = RebindTypes(method, compilation, model, position);
        return types.IsDefault
            ? null
            : new(model.Compilation, definition.Construct(types, method.TypeArgumentNullableAnnotations));
    }

    public static ImmutableArray<ITypeSymbol> RebindTypes(
        IMethodSymbol method,
        Compilation compilation,
        SemanticModel target,
        int position)
    {
        var names = GeneratedTypeNames.For(compilation);
        var types = ImmutableArray.CreateBuilder<ITypeSymbol>(method.Arity);
        for (var i = 0; i < method.Arity; i++)
        {
            var name = names.Format(
                method.TypeArguments[i].WithNullableAnnotation(method.TypeArgumentNullableAnnotations[i]));
            if (target
                    .GetSpeculativeTypeInfo(
                        position,
                        SyntaxFactory.ParseTypeName(name),
                        SpeculativeBindingOption.BindAsTypeOrNamespace)
                    .Type
                is not { TypeKind: not TypeKind.Error } type)
            {
                return default;
            }
            types.Add(type);
        }
        return types.MoveToImmutable();
    }

    public ITypeSymbol Apply(ITypeSymbol type)
    {
        switch (type)
        {
            case ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Method } parameter
                when SymbolEqualityComparer.Default.Equals(
                    parameter.DeclaringMethod?.OriginalDefinition,
                    method.OriginalDefinition):
                var argument = method
                    .TypeArguments[parameter.Ordinal]
                    .WithNullableAnnotation(method.TypeArgumentNullableAnnotations[parameter.Ordinal]);
                return parameter.NullableAnnotation == NullableAnnotation.Annotated
                    ? argument.WithNullableAnnotation(NullableAnnotation.Annotated)
                    : argument;
            case IArrayTypeSymbol array:
                var element = Apply(array.ElementType);
                return SymbolEqualityComparer.IncludeNullability.Equals(element, array.ElementType)
                    ? array
                    : compilation
                        .CreateArrayTypeSymbol(element, array.Rank, element.NullableAnnotation)
                        .WithNullableAnnotation(array.NullableAnnotation);
            case INamedTypeSymbol { TypeKind: not TypeKind.Error } named:
                return ApplyNamed(named);
            default:
                return type;
        }
    }

    private ITypeSymbol ApplyNamed(INamedTypeSymbol type)
    {
        var container = type.ContainingType;
        var mappedContainer = container is null ? null : (INamedTypeSymbol)ApplyNamed(container);
        var arguments = ReadArguments(type.TypeArguments);
        if (arguments.IsDefault && SymbolEqualityComparer.IncludeNullability.Equals(container, mappedContainer))
        {
            return type;
        }

        if (type.IsTupleType)
        {
            var elements = ReadArguments([.. type.TupleElements.Select(static field => field.Type)]);
            return compilation.CreateTupleTypeSymbol(
                elements,
                [.. type.TupleElements.Select(static field => field.IsExplicitlyNamedTupleElement ? field.Name : null)],
                elementNullableAnnotations: [.. elements.Select(static element => element.NullableAnnotation)]);
        }

        var definition = type.ConstructedFrom;
        if (!SymbolEqualityComparer.IncludeNullability.Equals(container, mappedContainer))
        {
            definition = mappedContainer!
                .GetTypeMembers(type.Name, type.Arity)
                .First(candidate =>
                    SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, type.OriginalDefinition)
                );
        }
        if (definition.Arity != 0)
        {
            var types = arguments.IsDefault ? type.TypeArguments : arguments;
            definition = definition.Construct(types, [.. types.Select(static item => item.NullableAnnotation)]);
        }
        return definition.WithNullableAnnotation(type.NullableAnnotation);
    }

    public IMethodSymbol Apply(IMethodSymbol symbol)
    {
        var arguments = ReadArguments(symbol.TypeArguments);
        var containing = (INamedTypeSymbol)ApplyNamed(symbol.ContainingType);
        var containerChanged = !SymbolEqualityComparer.IncludeNullability.Equals(containing, symbol.ContainingType);
        if (arguments.IsDefault && !containerChanged)
        {
            return symbol;
        }

        var definition = symbol.ConstructedFrom;
        if (containerChanged)
        {
            var original = (symbol.ReducedFrom ?? symbol).OriginalDefinition;
            var member = containing
                .GetMembers(original.Name)
                .OfType<IMethodSymbol>()
                .FirstOrDefault(candidate =>
                    SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, original)
                );
            if (member is null)
            {
                return symbol;
            }
            definition =
                symbol.ReceiverType is { } receiver && symbol.ReducedFrom is not null
                    ? member.ReduceExtensionMethod(Apply(receiver)) ?? definition
                    : member;
        }
        return definition.Arity == 0 ? definition
            : arguments.IsDefault ? definition.Construct(symbol.TypeArguments, symbol.TypeArgumentNullableAnnotations)
            : definition.Construct(arguments, [.. arguments.Select(static type => type.NullableAnnotation)]);
    }

    private ImmutableArray<ITypeSymbol> ReadArguments(ImmutableArray<ITypeSymbol> types)
    {
        ImmutableArray<ITypeSymbol>.Builder? mapped = null;
        for (var i = 0; i < types.Length; i++)
        {
            var type = Apply(types[i]);
            if (!SymbolEqualityComparer.IncludeNullability.Equals(type, types[i]))
            {
                mapped ??= types.ToBuilder();
                mapped[i] = type;
            }
        }
        return mapped?.MoveToImmutable() ?? default;
    }
}
