using Foam.Analyzers.Analysis;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Helpers;

internal static class PrivateStepDeclaration
{
    public static bool IsComposition(INamedTypeSymbol? owner, KnownTypeSymbols symbols)
        => owner is { IsRecord: true }
        && owner.GetAttributes().Any(attribute => symbols.IsStep(attribute.AttributeClass))
        && owner
            .GetMembers("Execute")
            .OfType<IMethodSymbol>()
            .Any(method => method.ReturnType.IsDefinition(symbols.Step));

    public static bool IsReservedOrOverloaded(IMethodSymbol method)
        => method.Name is "Equals" or "Deconstruct" or "RunAsync"
        || method.ContainingType.GetMembers(method.Name).Length != 1;

    public static bool IsStepInput(IParameterSymbol input, KnownTypeSymbols symbols)
        => input.Type.IsDefinition(symbols.Step)
        || input.Type.AllInterfaces.Any(type => type.IsDefinition(symbols.Step));

    public static DiagnosticInfo? ReadInvalidCall(
        ISymbol member,
        SemanticModel model,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken,
        OverloadBinder? overloads)
    {
        foreach (var reference in member.DeclaringSyntaxReferences)
        {
            var syntax = reference.GetSyntax(cancellationToken);
            if (syntax is not (MethodDeclarationSyntax or PropertyDeclarationSyntax))
            {
                continue;
            }
            var stepCalls = syntax
                .DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .Where(static call => SymbolExtensions.NameOf(call.Expression) == "Step");
            foreach (var call in stepCalls)
            {
                var method = syntax as MethodDeclarationSyntax;
                if (ReadMisuse(call, method, member as IMethodSymbol, isComposition: true, symbols) is not { } issue)
                {
                    continue;
                }
                var semantic =
                    syntax.SyntaxTree == model.SyntaxTree
                        ? model
                        : model.Compilation.GetSemanticModel(syntax.SyntaxTree);
                if (method is not null
                    && FailingPattern.Find(semantic, method, cancellationToken) is not null)
                {
                    break;
                }
                var bound = overloads is null
                    ? semantic.GetSymbolInfo(call, cancellationToken).Symbol
                    : overloads.BindInvocation(call, cancellationToken);
                if (bound is not null && PrivateStepSyntax.IsFlowStep(bound, symbols))
                {
                    return issue.Build();
                }
                if (bound is null)
                {
                    // Include the generated factories before ruling out an application method named Step.
                    var group = overloads is null
                        ? semantic.GetMemberGroup(call.Expression, cancellationToken)
                        : overloads.ReadMemberGroup(call, cancellationToken);
                    if (PrivateStepSyntax.IsFlowStepGroup(group, symbols))
                    {
                        return issue.Build();
                    }
                }
            }
        }
        return member is IMethodSymbol { PartialImplementationPart: { } implementation }
            ? ReadInvalidCall(implementation, model, symbols, cancellationToken, overloads)
            : null;
    }

    public static FoamDiagnosticBuilder? ReadMisuse(
        InvocationExpressionSyntax call,
        MethodDeclarationSyntax? syntax,
        IMethodSymbol? method,
        bool isComposition,
        KnownTypeSymbols symbols)
    {
        if (!isComposition
            || method is not { MethodKind: MethodKind.Ordinary, Name: not "Execute" }
            || method.IsPartialDefinition
            || method.PartialDefinitionPart is not null
            || !method.ReturnType.IsDefinition(symbols.Step)
            || syntax is null
            || PrivateStepSyntax.ReadBody(syntax)?.Span != call.Span)
        {
            return Make(call, method?.ContainingType.GetStepIdentity().DisplayName, PrivateStepDeclaration_Placement);
        }

        var owner = method.ContainingType.GetStepIdentity().DisplayName;
        var name = method.Name;
        if (method.DeclaredAccessibility != Accessibility.Private)
        {
            return Make(
                call,
                owner,
                string.Format(
                    PrivateStepDeclaration_Accessibility,
                    owner,
                    name,
                    SyntaxFacts.GetText(method.DeclaredAccessibility)));
        }
        if (method.IsGenericMethod)
        {
            return Make(call, owner, string.Format(PrivateStepDeclaration_Generic, owner, name));
        }
        if (IsReservedOrOverloaded(method))
        {
            return Make(call, owner, string.Format(PrivateStepDeclaration_Name, owner, name));
        }
        foreach (var input in method.Parameters)
        {
            if (input.RefKind != RefKind.None)
            {
                return Make(call, owner, string.Format(PrivateStepDeclaration_ByReference, owner, name, input.Name));
            }
            if (IsStepInput(input, symbols))
            {
                return Make(call, owner, string.Format(PrivateStepDeclaration_StepInput, owner, name, input.Name));
            }
        }

        if (call.ArgumentList.Arguments is not { Count: 1 } arguments)
        {
            return Make(call, owner, PrivateStepDeclaration_Placement);
        }
        if (PrivateStepSyntax.ReadExcessServices(call) is { } parameters)
        {
            return Make(
                call,
                owner,
                string.Format(
                    PrivateStepDeclaration_ServiceLimit,
                    owner,
                    name,
                    parameters.Parameters.Count,
                    PrivateStepSyntax.MaxServices));
        }
        var argument = SymbolExtensions.Unwrap(arguments[0].Expression);
        var untyped = argument switch
        {
            SimpleLambdaExpressionSyntax simple => simple.Parameter,
            ParenthesizedLambdaExpressionSyntax lambda => lambda.ParameterList.Parameters.FirstOrDefault(p =>
                p.Type is null
            ),
            _ => null
        };
        if (untyped is not null)
        {
            return Make(
                call,
                owner,
                string.Format(PrivateStepDeclaration_ParameterType, owner, name, untyped.Identifier.ValueText));
        }
        return argument is ParenthesizedLambdaExpressionSyntax
            ? null
            : Make(call, owner, string.Format(PrivateStepDeclaration_Lambda, owner, name, argument));
    }

    public static FoamDiagnosticBuilder OutsideExecute(SyntaxNode syntax, IMethodSymbol method)
    {
        var owner = method.ContainingType.GetStepIdentity().DisplayName;
        return Make(syntax, owner, string.Format(PrivateStepDeclaration_OutsideExecute, owner, method.Name));
    }

    public static FoamDiagnosticBuilder PassedAsValue(SyntaxNode syntax, IMethodSymbol method)
    {
        var owner = method.ContainingType.GetStepIdentity().DisplayName;
        return Make(syntax, owner, string.Format(PrivateStepDeclaration_PassedAsValue, owner, method.Name));
    }

    private static FoamDiagnosticBuilder Make(SyntaxNode syntax, string? owner, string message)
        => FoamDiagnosticBuilder.Create(Errors.PrivateStepUsage, syntax.GetLocation()).Step(owner ?? "").What(message);
}
