using System.Collections.Immutable;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Inspectors;

/// <summary>
/// Discovers the private plans reached at call sites, including calls in other private plans.
/// </summary>
internal sealed class PrivateCompositions(InspectionContext owner)
{
    private readonly Dictionary<ISymbol, StepIdentityInfo> _methods = [with(SymbolEqualityComparer.Default)];
    private readonly Dictionary<ISymbol, int> _constructions = [with(SymbolEqualityComparer.IncludeNullability)];
    private readonly List<(IMethodSymbol Method, StepIdentityInfo Identity, int Construction, int Parent)> _pending =
    [];
    private readonly Dictionary<ISymbol, (IMethodSymbol Method, DiagnosticInfo Rejection)> _rejectedMethods =
    [
        with(SymbolEqualityComparer.Default)
    ];

    public const int ConstructionLimit = 8192;
    public const int ConstructionLimitExceeded = -1;

    public int Count => _pending.Count;

    public bool HasCalls => Count != 0 || _rejectedMethods.Count != 0;

    public int Current { get; set; } = -1;

    public IEnumerable<(IMethodSymbol Method, DiagnosticInfo Rejection)> RejectedMethods
        => _rejectedMethods.Where(pair => !_methods.ContainsKey(pair.Key)).Select(static pair => pair.Value);

    public (IMethodSymbol Method, StepIdentityInfo Identity, int Construction, int Parent) this[int index]
        => _pending[index];

    public (StepIdentityInfo Identity, int Construction, IMethodSymbol Method)? Find(
        ExpressionSyntax syntax,
        InspectionContext context,
        OverloadBinder overloads,
        out DiagnosticInfo? rejection)
    {
        rejection = null;
        var target = syntax is InvocationExpressionSyntax call ? call.Expression : syntax;
        if (SymbolExtensions.NameOf(target) is not { } name
            || owner.Type.GetMembers(name).IsEmpty)
        {
            return null;
        }

        var info = context.SemanticModel.GetSymbolInfo(syntax, context.CancellationToken);
        var candidate = info.Symbol ?? (info.CandidateSymbols.Length == 1 ? info.CandidateSymbols[0] : null);
        if (candidate is null && syntax is not InvocationExpressionSyntax)
        {
            var group = context.SemanticModel.GetMemberGroup(syntax, context.CancellationToken);
            candidate = group.Length == 1 ? group[0] : null;
            if (candidate is null
                && overloads.BindMethod(syntax, context.CancellationToken) is { } inferred)
            {
                candidate = owner
                    .Type.GetMembers(name)
                    .OfType<IMethodSymbol>()
                    .FirstOrDefault(method => SameDeclaration(method, inferred));
            }
        }
        if (candidate is not IMethodSymbol method)
        {
            return null;
        }
        rejection = PrivateMethodDiagnostics.Declaration(method, owner.Type, owner.Symbols);
        if (rejection is not null || !IsCandidate(method, owner.Type, owner.Symbols))
        {
            return null;
        }

        var definition = method.OriginalDefinition;
        if (PrivateMethodDiagnostics.HasOtherReceiver(syntax, method))
        {
            rejection = PrivateMethodDiagnostics.OtherReceiver(syntax, method);
            RememberRejectedMethod(rejection);
            return null;
        }
        ITypeSymbol? unavailable = null;
        var bound = Recover(method, definition, info.Symbol is IMethodSymbol);
        var names = GeneratedTypeNames.For(context.SemanticModel.Compilation);
        unavailable ??= bound
            ?.TypeArguments.Select(names.FindUnavailable)
            .FirstOrDefault(static item => item is not null);
        if (unavailable is not null)
        {
            var step = owner.Type.GetStepIdentity().DisplayName;
            rejection = TypeNameDiagnostic
                .Build(syntax.GetLocation(), step, TypeNameDiagnostic.Reason(unavailable), unavailable.TypeName())
                .PlanRejection(PrivateCompositionNames.TypeArgumentRejection, step)
                .Build() with
            {
                PrivateBodySite = true
            };
            RememberRejectedMethod(rejection);
            return null;
        }
        if (bound is null)
        {
            rejection = PrivateMethodDiagnostics.MissingTypeArguments(syntax, method);
            RememberRejectedMethod(rejection);
            return null;
        }

        if (!_methods.TryGetValue(definition, out var identity))
        {
            identity = Identity(method);
            _methods.Add(definition, identity);
            _pending.Add((definition, identity, 0, -1));
        }
        if (!method.IsGenericMethod
            || Current >= 0 && _pending[Current] is { Construction: 0, Method.Arity: > 0 })
        {
            return (identity, 0, bound);
        }

        method = context.Substitute(bound);
        if (_constructions.TryGetValue(method, out var index))
        {
            return (identity, index + 1, method);
        }
        for (var parent = Current; parent >= 0; parent = _pending[parent].Parent)
        {
            var ancestor = _pending[parent];
            if (ancestor.Identity == identity)
            {
                // Keep the dependency edge without expanding the recursive type. The graph rejects this cycle.
                return (identity, ancestor.Construction, method);
            }
        }
        if (_constructions.Count >= ConstructionLimit)
        {
            return (identity, ConstructionLimitExceeded, method);
        }
        index = _pending.Count;
        _constructions.Add(method, index);
        _pending.Add((method, identity, index + 1, Current));
        return (identity, index + 1, method);

        void RememberRejectedMethod(DiagnosticInfo issue)
        {
            if (!_rejectedMethods.ContainsKey(definition))
            {
                _rejectedMethods.Add(definition, (definition, issue));
            }
        }

        IMethodSymbol? Recover(IMethodSymbol candidate, IMethodSymbol definition, bool isBound)
        {
            if (isBound || candidate.Arity == 0)
            {
                return candidate;
            }

            var callee = target is MemberAccessExpressionSyntax member ? member.Name : target;
            if (callee is GenericNameSyntax generic && generic.Arity == candidate.Arity)
            {
                var types = generic
                    .TypeArgumentList.Arguments.Select(type =>
                    {
                        var resolved = context.SemanticModel.GetTypeInfo(type, context.CancellationToken).Type;
                        return type is NullableTypeSyntax
                            ? resolved?.WithNullableAnnotation(NullableAnnotation.Annotated)
                            : resolved;
                    })
                    .ToArray();
                return types.All(static type => type is { TypeKind: not TypeKind.Error })
                    ? Construct(definition, types!)
                    : null;
            }
            if (overloads.BindMethod(syntax, context.CancellationToken) is not { } inferred
                || !SameDeclaration(definition, inferred))
            {
                return null;
            }

            var inferredNames = GeneratedTypeNames.For(overloads.CompilationWithFactories);
            unavailable = inferred
                .TypeArguments.Select(inferredNames.FindUnavailable)
                .FirstOrDefault(static type => type is not null);
            if (unavailable is not null)
            {
                return null;
            }
            var arguments = MethodTypeArguments.RebindTypes(
                inferred,
                overloads.CompilationWithFactories,
                context.SemanticModel,
                syntax.SpanStart);
            return arguments.IsDefault
                ? null
                : definition.Construct(arguments, inferred.TypeArgumentNullableAnnotations);
        }
    }

    private static bool SameDeclaration(IMethodSymbol definition, IMethodSymbol inferred)
        => inferred.OriginalDefinition.DeclaringSyntaxReferences.Any(reference =>
            definition.DeclaringSyntaxReferences.Any(declared =>
                declared.SyntaxTree == reference.SyntaxTree && declared.Span == reference.Span
            )
        );

    private static IMethodSymbol Construct(IMethodSymbol definition, ITypeSymbol[] arguments)
        => definition.Construct(
            arguments.ToImmutableArray(),
            arguments.Select(static type => type.NullableAnnotation).ToImmutableArray());

    public StepIdentityInfo Identity(IMethodSymbol method)
    {
        var ownerIdentity = owner.Type.GetStepIdentity();
        return new(ownerIdentity.DisplayName, method.Name, method.Arity, ownerIdentity.IsGrouped)
        {
            PrivateOwnerArity = owner.Type.Arity
        };
    }

    public const string PlanHintPrefix = "Foam.PlanNodes.";

    public static INamedTypeSymbol? FindGeneratedType(
        INamedTypeSymbol owner,
        string name,
        CancellationToken token,
        bool includeRejected = false)
        => owner
            .GetTypeMembers(PrivateCompositionNames.Type(name))
            .FirstOrDefault(type =>
                type.DeclaringSyntaxReferences.Any(reference =>
                    GeneratedTree.IsFromFoam(reference.SyntaxTree, PlanHintPrefix, token)
                    || includeRejected && GeneratedTree.IsFromFoam(reference.SyntaxTree, "Foam.RejectedPlan.", token)
                )
            );

    public static bool IsCandidate(IMethodSymbol method, INamedTypeSymbol owner, KnownTypeSymbols symbols)
    {
        var definition = method.OriginalDefinition;
        return PrivateMethodDiagnostics.IsPrivateStepMethod(method, owner, symbols)
            && !definition.IsPartialDefinition
            && definition.PartialDefinitionPart is null
            && definition.RefKind == RefKind.None
            && definition.DeclaringSyntaxReferences.Length == 1
            && owner.GetMembers(method.Name).Length == 1
            && definition.Parameters.All(input =>
                input.RefKind == RefKind.None && !PrivateMethodDiagnostics.IsStepInput(input, symbols)
            );
    }
}
