using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analysis;

internal static class PrivateResultMethods
{
    public const string CopyOperation = "ResultMethod";
    public const string ErrorWitness = "ResultMethod";
    public const string MethodGroupRejection = "private result method group";

    public static bool IsCandidate(IMethodSymbol method, INamedTypeSymbol? owner, KnownTypeSymbols symbols)
        => !method.IsAsync && method.RefKind == RefKind.None && method.Name != "Execute"
        && LeafOutcomes.IsPrivateResultMethod(method, owner, symbols);

    public static IMethodSymbol? FindCall(
        SemanticModel model,
        SymbolInfo binding,
        InvocationExpressionSyntax call,
        INamedTypeSymbol? owner,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        if (binding.Symbol is IMethodSymbol selected && IsCandidate(selected, owner, symbols))
        {
            return selected;
        }
        if (binding.Symbol is not null
            && (
                owner is null
                || !owner
                    .GetMembers(SymbolExtensions.NameOf(call.Expression) ?? "")
                    .OfType<IMethodSymbol>()
                    .Any(method => IsCandidate(method, owner, symbols))
                || !NeedsFactoryBinding(model, binding, call, cancellationToken)))
        {
            return null;
        }

        return binding
                .CandidateSymbols.OfType<IMethodSymbol>()
                .FirstOrDefault(method => IsCandidate(method, owner, symbols))
            ?? model
                .GetMemberGroup(call.Expression, cancellationToken)
                .OfType<IMethodSymbol>()
                .FirstOrDefault(method => IsCandidate(method, owner, symbols));
    }

    public static bool NeedsFactoryBinding(
        SemanticModel model,
        SymbolInfo binding,
        InvocationExpressionSyntax call,
        CancellationToken cancellationToken)
    {
        return binding.Symbol is not IMethodSymbol method
            || HasUnknownArguments(method)
            || call.ArgumentList.Arguments.Any(argument => IsUncertain(argument.Expression))
            || call.Expression is MemberAccessExpressionSyntax { Expression: var receiver }
                && model.GetSymbolInfo(receiver, cancellationToken).Symbol is not INamespaceOrTypeSymbol
                && IsUncertain(receiver);

        bool IsUncertain(ExpressionSyntax expression)
            => model.GetTypeInfo(expression, cancellationToken).Type is { } type
                && (
                    type.TypeKind == TypeKind.Error
                    || expression is not (ThisExpressionSyntax or BaseExpressionSyntax)
                        && type.HasAttribute(KnownTypeSymbols.GetOrCreate(model.Compilation).StepAttribute))
            || UnboundValues.IsUncertain(model, expression, cancellationToken);
    }

    public static bool HasUnknownArguments(IMethodSymbol method)
        => method.TypeArguments.Any(static type =>
            SymbolExtensions.HasTypePart(type, static part => part.TypeKind == TypeKind.Error)
        );

    public static IMethodSymbol? Rebind(
        IMethodSymbol method,
        Compilation source,
        SemanticModel model,
        int position,
        CancellationToken cancellationToken)
    {
        if (model.Compilation == source)
        {
            return method;
        }
        if (method.OriginalDefinition.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken)
                is not MethodDeclarationSyntax declaration
            || model
                .Compilation.GetSemanticModel(declaration.SyntaxTree)
                .GetDeclaredSymbol(declaration, cancellationToken)
                is not IMethodSymbol definition)
        {
            return null;
        }
        if (method.Arity == 0)
        {
            return definition;
        }

        var types = MethodTypeArguments.RebindTypes(method, source, model, position);
        return types.IsDefault ? null : definition.Construct(types, method.TypeArgumentNullableAnnotations);
    }

    public static MethodDeclarationSyntax? FindBody(IMethodSymbol method, CancellationToken cancellationToken)
        => (method.PartialImplementationPart ?? method)
            .DeclaringSyntaxReferences.FirstOrDefault()
            ?.GetSyntax(cancellationToken)
            is MethodDeclarationSyntax declaration
        && (declaration.Body is not null || declaration.ExpressionBody is not null)
            ? declaration
            : null;
}
