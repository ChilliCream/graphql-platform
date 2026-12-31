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
                    && usingResolver.Resolve(model, directive) is { Count: > 0 } imports)
                {
                    (_staticImports ??= []).AddRange(imports);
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

    public bool HasFactoryQualifier(
        ExpressionSyntax expression,
        out FactoryReceiverInfo? receiver,
        OverloadBinder? overloads = null)
    {
        receiver = null;
        var target = expression is InvocationExpressionSyntax call ? call.Expression : expression;
        if (target is MemberAccessExpressionSyntax grouped
            && FindGroupedQualifier(model, grouped, symbols, cancellationToken) is { } group)
        {
            if (!IsGroupInScope(group, grouped.SpanStart)
                || model.GetSymbolInfo(expression, cancellationToken).Symbol is IMethodSymbol method
                    && !method.HasAttribute(symbols.StepFactoryAttribute)
                    // A static extension visible before generation can lose to a local factory in a nearer scope.
                    && (
                        method is not { IsStatic: true, ContainingType.IsExtension: true }
                        || !SymbolEqualityComparer.Default.Equals(group.ContainingAssembly, model.Compilation.Assembly)
                        || overloads?.BindsFactory(expression, cancellationToken) is not true))
            {
                return false;
            }
            receiver = FactoryUsingResolver.ResolveGroup(group, model.Compilation);
            return true;
        }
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

    private static INamedTypeSymbol? FindGroupedQualifier(
        SemanticModel model,
        MemberAccessExpressionSyntax member,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken,
        bool requireWrittenArity = false)
        => model.GetSymbolInfo(member.Expression, cancellationToken).Symbol is INamedTypeSymbol group
        && HasGroupedStep(group, member.Name, symbols, requireWrittenArity)
            ? group
            : null;

    public bool HasAmbiguousGroupQualifier(MemberAccessExpressionSyntax member)
        => model.GetSymbolInfo(member.Expression, cancellationToken)
            is { CandidateReason: CandidateReason.Ambiguous, CandidateSymbols: var candidates }
        && candidates.OfType<INamedTypeSymbol>().Any(group => HasGroupedStep(group, member.Name, symbols));

    private static bool HasGroupedStep(
        INamedTypeSymbol group,
        SimpleNameSyntax name,
        KnownTypeSymbols symbols,
        bool requireWrittenArity = false)
        => group
            .GetTypeMembers(name.Identifier.ValueText)
            .Any(step =>
                step.HasAttribute(symbols.StepAttribute)
                && (step.IsRecord || step.TypeKind == TypeKind.Struct && step.DeclaringSyntaxReferences.IsEmpty)
                && step.GetFactoryAccessibility() != Accessibility.Private
                && (step.Arity == name.Arity || !requireWrittenArity && name.Arity == 0)
            );

    public static bool CanBindToGroupedType(
        SemanticModel model,
        MemberAccessExpressionSyntax member,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
        => FindGroupedQualifier(model, member, symbols, cancellationToken, requireWrittenArity: true) is not null;

    public static INamespaceOrTypeSymbol? FindQualifiedSourceScope(
        SemanticModel model,
        MemberAccessExpressionSyntax member,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
        => member.Expression is IdentifierNameSyntax { Identifier.ValueText: "Steps" }
            ? model.GetEnclosingSymbol(member.SpanStart, cancellationToken)?.ContainingNamespace
        : FindGroupedQualifier(model, member, symbols, cancellationToken) is { } group
        && SymbolEqualityComparer.Default.Equals(group.ContainingAssembly, model.Compilation.Assembly)
            ? group : null;

    private bool IsGroupInScope(INamedTypeSymbol group, int position)
    {
        var ns = group.ContainingNamespace;
        var path = group.GetStepPath();
        if (_staticImports?.Any(import => import.Receiver.IsGroup && import.Receiver.Namespace == path) == true)
        {
            return true;
        }
        for (var scope = owner.ContainingNamespace; scope is not null; scope = scope.ContainingNamespace)
        {
            var merged = model.Compilation.GetCompilationNamespace(scope) ?? scope;
            if (merged.ConstituentNamespaces.Contains(ns, SymbolEqualityComparer.Default))
            {
                return true;
            }
        }
        return model
            .GetImportScopes(position, cancellationToken)
            .Any(scope =>
                scope.Imports.Any(import =>
                    import.NamespaceOrType is INamespaceSymbol imported
                    && imported.ConstituentNamespaces.Any(part => SymbolEqualityComparer.Default.Equals(part, ns))
                )
            );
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
