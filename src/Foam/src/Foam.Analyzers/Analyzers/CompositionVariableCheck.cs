using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Finds the variables of a condition that the emitted plan passes to a branch, although another generator declares
/// their type as a ref struct, which cannot be the type of a plan value.
/// </summary>
internal static class CompositionVariableCheck
{
    public static IEnumerable<(SingleVariableDesignationSyntax Variable, ITypeSymbol Type)> FindRefStructs(
        SemanticModel model,
        MethodDeclarationSyntax syntax,
        INamedTypeSymbol owner,
        SyntaxTree? planTree,
        CancellationToken cancellationToken)
    {
        IFieldSymbol[]? planVariables = null;
        foreach (var variable in syntax.DescendantNodes().OfType<SingleVariableDesignationSyntax>())
        {
            if (model.GetDeclaredSymbol(variable, cancellationToken)
                is not ILocalSymbol { Type: { IsRefLikeType: true } type } local)
            {
                continue;
            }

            planVariables ??=
            [
                .. owner
                    .GetTypeMembers("__FoamPlanHolder")
                    .SelectMany(static holder => holder.GetMembers())
                    .OfType<IFieldSymbol>()
                    .Where(field => field.DeclaringSyntaxReferences.Any(item => item.SyntaxTree == planTree))
            ];
            // The plan has a variable only for a branch that reads it. An underscore at the end keeps names apart.
            var name = ("Variable_" + local.Name).TrimEnd('_');
            if (planVariables.Any(field =>
                    field.Name.TrimEnd('_') == name
                    && field.Type is INamedTypeSymbol { Arity: 1 } parameter
                    && SymbolEqualityComparer.Default.Equals(parameter.TypeArguments[0], type)
                ))
            {
                yield return (variable, type);
            }
        }
    }
}
