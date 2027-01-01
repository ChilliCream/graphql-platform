using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Inspectors;

/// <summary>
/// Discovers the private plans reached at call sites, including calls in other private plans.
/// </summary>
internal sealed class PrivateCompositions(InspectionContext owner)
{
    private readonly Dictionary<ISymbol, StepIdentityInfo> _methods = [with(SymbolEqualityComparer.Default)];
    private readonly List<(IMethodSymbol Method, StepIdentityInfo Identity)> _pending = [];

    public int Count => _pending.Count;

    public (IMethodSymbol Method, StepIdentityInfo Identity) this[int index] => _pending[index];

    public StepIdentityInfo? Find(ExpressionSyntax syntax, InspectionContext context)
    {
        var target = syntax is InvocationExpressionSyntax call ? call.Expression : syntax;
        if (SymbolExtensions.NameOf(target) is not { } name
            || owner.Type.GetMembers(name).IsEmpty)
        {
            return null;
        }

        var info = context.SemanticModel.GetSymbolInfo(syntax, context.CancellationToken);
        if ((info.Symbol ?? (info.CandidateSymbols.Length == 1 ? info.CandidateSymbols[0] : null))
                is not IMethodSymbol method
            || !IsCandidate(method, owner.Type, owner.Symbols)
            || !method.IsStatic
                && target is MemberAccessExpressionSyntax { Expression: var receiver }
                && SymbolExtensions.Unwrap(receiver) is not ThisExpressionSyntax)
        {
            return null;
        }

        var definition = method.OriginalDefinition;
        if (!_methods.TryGetValue(definition, out var identity))
        {
            var ownerIdentity = owner.Type.GetStepIdentity();
            identity = new(ownerIdentity.DisplayName, method.Name, 0, ownerIdentity.IsGrouped)
            {
                PrivateOwnerArity = owner.Type.Arity
            };
            _methods.Add(definition, identity);
            _pending.Add((definition, identity));
        }
        return identity;
    }

    public const string PlanHintPrefix = "Foam.PlanNodes.";

    public static INamedTypeSymbol? FindGeneratedType(
        INamedTypeSymbol owner,
        string name,
        CancellationToken token,
        bool includeRejected = false)
        => owner
            .GetTypeMembers(PrivateCompositionNames.Type(name), 0)
            .FirstOrDefault(type =>
                type.DeclaringSyntaxReferences.Any(reference =>
                    GeneratedTree.IsFromFoam(reference.SyntaxTree, PlanHintPrefix, token)
                    || includeRejected && GeneratedTree.IsFromFoam(reference.SyntaxTree, "Foam.RejectedPlan.", token)
                )
            );

    public static bool IsCandidate(IMethodSymbol method, INamedTypeSymbol owner, KnownTypeSymbols symbols)
        => method
            is
        {
            DeclaredAccessibility: Accessibility.Private,
            MethodKind: MethodKind.Ordinary,
            IsGenericMethod: false,
            IsPartialDefinition: false,
            PartialDefinitionPart: null,
            RefKind: RefKind.None,
            Name: not "Execute",
            DeclaringSyntaxReferences.Length: 1
        }
        && method.ReturnType.IsDefinition(symbols.Step)
        && SymbolEqualityComparer.Default.Equals(method.ContainingType, owner)
        && owner.GetMembers(method.Name).Length == 1
        && method.Parameters.All(input =>
            input.RefKind == RefKind.None
            && !input.Type.IsDefinition(symbols.Step)
            && !input.Type.AllInterfaces.Any(type => type.IsDefinition(symbols.Step))
            && !input.Type.HasAttribute(symbols.StepAttribute)
        );
}
