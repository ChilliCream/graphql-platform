using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Binding;

/// <summary>
/// Reads the factory forms that Foam accepts in a composition.
/// </summary>
internal sealed class FactoryNameResolver(
    SemanticModel model,
    INamedTypeSymbol owner,
    FactoryUsingResolver usingResolver,
    KnownTypeSymbols symbols,
    CancellationToken cancellationToken)
{
    private List<FactoryImportInfo>? _staticImports;

    public void ReadDirectives(MethodDeclarationSyntax method)
    {
        foreach (var scope in method.Ancestors())
        {
            var directives = scope switch
            {
                BaseNamespaceDeclarationSyntax ns => ns.Usings,
                CompilationUnitSyntax unit => unit.Usings,
                _ => default
            };
            foreach (var directive in directives)
            {
                if (directive.GlobalKeyword.RawKind == 0
                    && usingResolver.Resolve(model, directive) is { } import)
                {
                    (_staticImports ??= []).Add(import);
                }
            }
        }
        foreach (var import in usingResolver.ResolveGlobalImports())
        {
            (_staticImports ??= []).Add(import);
        }
    }

    public EquatableArray<FactoryImportInfo> BuildImports() => _staticImports is null ? default : new(_staticImports);

    public IEnumerable<FactoryReceiverInfo> GetImportNamespaces(FactoryReceiverInfo? qualifier)
    {
        if (qualifier is { } qualified)
        {
            yield return qualified;
        }
        else if (_staticImports is not null)
        {
            foreach (var import in _staticImports)
            {
                yield return import.Receiver;
            }
        }
    }

    public IEnumerable<string> GetFactoryNamespaces(FactoryReceiverInfo? qualifier)
    {
        if (qualifier is { CanContainSourceFactory: true } qualified)
        {
            yield return qualified.Namespace;
        }
        else if (qualifier is null && _staticImports is not null)
        {
            foreach (var import in _staticImports)
            {
                if (import.Receiver.CanContainSourceFactory)
                {
                    yield return import.Receiver.Namespace;
                }
            }
        }
    }

    public bool HasFactoryQualifier(ExpressionSyntax expression, out FactoryReceiverInfo? receiver)
    {
        receiver = null;
        var target = expression is InvocationExpressionSyntax call ? call.Expression : expression;
        var scope = target is MemberAccessExpressionSyntax member
            ? member.Expression switch
            {
                IdentifierNameSyntax { Identifier.ValueText: "Steps" } => owner.ContainingNamespace,
                MemberAccessExpressionSyntax
                {
                    Name: IdentifierNameSyntax { Identifier.ValueText: "Steps" }
                } qualified => model.GetSymbolInfo(qualified.Expression, cancellationToken).Symbol as INamespaceSymbol,
                AliasQualifiedNameSyntax { Name: IdentifierNameSyntax { Identifier.ValueText: "Steps" } } qualified =>
                    FactoryUsingResolver.BindNamespaceAlias(model, qualified, cancellationToken),
                _ => null
            }
            : null;
        if (scope is not null)
        {
            receiver = FactoryUsingResolver.ResolveQualifiedSteps(scope, model.Compilation);
            return true;
        }
        return target
            is MemberAccessExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Steps" }
                    or AliasQualifiedNameSyntax { Name.Identifier.ValueText: "Steps" }
            };
    }

    /// <summary>
    /// The names of the operations on <c>Foam.Flow</c> that a composition calls by their bare name.
    /// </summary>
    public static bool IsOperationName(string? name)
        => CompositionOperationTable.Has(name, CompositionOperationFlags.FlowFunction);

    // C# takes a member of the composition before a statically imported method of the same name.
    public bool BindsToMember(SimpleNameSyntax name)
    {
        var info = model.GetSymbolInfo(name, cancellationToken);
        // C# goes past a member that it cannot call or access.
        var symbol = info.CandidateReason is CandidateReason.NotInvocable or CandidateReason.Inaccessible
            ? null
            : info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
        // For an input, C# skips the property, which cannot be invoked, and finds the constructor parameter.
        var declaring = symbol
            is IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.Constructor } }
            ? symbol.ContainingType
            : symbol?.ContainingSymbol;
        for (var type = owner; type is not null; type = type.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(type, declaring))
            {
                return true;
            }
        }
        return false;
    }

    public bool IsFlowCall(InvocationExpressionSyntax call)
    {
        if (call.Expression is MemberAccessExpressionSyntax member)
        {
            return (model.GetSymbolInfo(member.Expression, cancellationToken).Symbol as INamedTypeSymbol).IsDefinition(
                symbols.Flow);
        }

        var info = model.GetSymbolInfo(call, cancellationToken);
        return info.Symbol is IMethodSymbol method
            ? method.ContainingType.IsDefinition(symbols.Flow)
            : info.CandidateSymbols.Length > 0
                && info.CandidateSymbols.All(candidate =>
                    candidate is IMethodSymbol method && method.ContainingType.IsDefinition(symbols.Flow)
                );
    }
}
