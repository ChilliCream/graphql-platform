using System.Collections.Immutable;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Inspectors;

/// <summary>
/// Holds semantic inputs and collectors for one marked declaration.
/// </summary>
internal sealed class InspectionContext(
    TypeDeclarationSyntax syntax,
    INamedTypeSymbol type,
    SemanticModel model,
    KnownTypeSymbols symbols,
    CancellationToken cancellationToken)
{
    public TypeDeclarationSyntax Syntax { get; } = syntax;

    public INamedTypeSymbol Type { get; } = type;

    public SemanticModel SemanticModel { get; private set; } = model;

    public KnownTypeSymbols Symbols { get; } = symbols;

    public CancellationToken CancellationToken { get; } = cancellationToken;

    public LocationInfo Site { get; init; } = LocationInfo.At(syntax.Identifier.GetLocation());

    public EquatableArray<DeclarationInfo> PrivateCompositions { get; set; }

    public MethodTypeArguments? TypeArguments { get; init; }

    public bool IsPrivateTemplate { get; init; }

    public ITypeSymbol? Substitute(ITypeSymbol? type) => type is null ? null : TypeArguments?.Apply(type) ?? type;

    public INamedTypeSymbol Substitute(INamedTypeSymbol type) => (INamedTypeSymbol)(TypeArguments?.Apply(type) ?? type);

    public IMethodSymbol Substitute(IMethodSymbol method) => TypeArguments?.Apply(method) ?? method;

    public List<DiagnosticInfo> Diagnostics { get; } = [];

    private SortedSet<string>? _aliases;
    private HashSet<SyntaxNode>? _guesses;
    private List<(string Fact, string Scope)>? _privateConditions;

    public EquatableArray<(string Fact, string Scope)> PrivateConditions
        => _privateConditions is null ? default : new(_privateConditions.Distinct());

    public EquatableArray<string> ExternAliases => _aliases is null ? default : new(_aliases);

    public bool HasUnnameableType { get; private set; }

    public void ReportErrorNameCollision(SyntaxNode site, string name)
    {
        HasUnnameableType = true;
        Diagnostics.Add(
            TypeNameDiagnostic.ErrorNameCollision(
                LocationInfo.At(site.GetLocation()),
                Type.GetStepIdentity().DisplayName,
                name));
    }

    public string? WriteType(
        ITypeSymbol type,
        SyntaxNode site,
        bool runtime = false,
        bool signature = false,
        bool insideDeclaringType = false,
        bool condition = false)
    {
        var compilation = SemanticModel.Compilation;
        var name = GeneratedTypeNames.For(compilation).Write(type, out var unavailable, out var aliases, runtime);
        var reason = unavailable is null ? null : TypeNameDiagnostic.Reason(unavailable);
        if (unavailable is null
            && condition
            && ImportedStepContracts.For(compilation).FindConditionNameCollision(type) is { } collision)
        {
            if (!HasUnnameableType)
            {
                HasUnnameableType = true;
                Diagnostics.Add(
                    TypeNameDiagnostic
                        .BuildCollision(
                            LocationInfo.At(site.GetLocation()),
                            Type.GetStepIdentity().DisplayName,
                            collision.Message)
                        .Build());
            }
            return null;
        }
        if (unavailable is null
            && FindInaccessible(type, signature) is { } inaccessible
            && (!insideDeclaringType || !SemanticModel.Compilation.IsSymbolAccessibleWithin(type, Type)))
        {
            unavailable = inaccessible;
            reason = TypeNameDiagnostic.Inaccessible;
        }
        if (unavailable is not null)
        {
            if (!HasUnnameableType)
            {
                HasUnnameableType = true;
                Diagnostics.Add(
                    TypeNameDiagnostic
                        .Build(site.GetLocation(), Type.GetStepIdentity().DisplayName, reason!, unavailable.TypeName())
                        .Build());
            }
            return null;
        }
        if (aliases is not null)
        {
            foreach (var alias in aliases.Values)
            {
                (_aliases ??= [with(StringComparer.Ordinal)]).Add(CSharpIdentifier.Escape(alias));
            }
        }
        return name;
    }

    private ITypeSymbol? FindInaccessible(ITypeSymbol type, bool signature)
    {
        switch (type)
        {
            case IArrayTypeSymbol array:
                return FindInaccessible(array.ElementType, signature);
            case INamedTypeSymbol named when named.SpecialType == SpecialType.None && named.TypeKind != TypeKind.Error:
                if (named.DeclaredAccessibility
                        is Accessibility.Private
                            or Accessibility.Protected
                            or Accessibility.ProtectedAndInternal
                    || named.DeclaredAccessibility == Accessibility.ProtectedOrInternal
                        && !named.IsInternalVisibleTo(SemanticModel.Compilation)
                    || signature
                        && Type.GetFactoryAccessibility() == Accessibility.Public
                        && named.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedOrInternal)
                {
                    return named;
                }
                if (named.ContainingType is { } parent
                    && FindInaccessible(parent, signature) is { } inaccessible)
                {
                    return inaccessible;
                }
                foreach (var argument in named.TypeArguments)
                {
                    if (FindInaccessible(argument, signature) is { } item)
                    {
                        return item;
                    }
                }
                break;
        }
        return null;
    }

    public EquatableArray<string> ReadConditions(
        ImmutableArray<AttributeData> attributes,
        ImmutableArray<INamedTypeSymbol> definitions,
        SyntaxNode site,
        bool runtime = false)
    {
        List<string>? names = null;
        foreach (var attribute in attributes)
        {
            if (attribute.AttributeClass.IsDefinition(definitions)
                && !AnswerProofInspector.DependsOnAnswer(attribute)
                && WriteCondition(attribute, site, runtime) is { } name)
            {
                (names ??= []).Add(name);
            }
        }
        return names is null ? default : new(names);
    }

    /// <summary>
    /// Writes the type argument of a condition attribute.
    /// </summary>
    public string? WriteCondition(AttributeData attribute, SyntaxNode site, bool runtime = false)
    {
        var condition = attribute.AttributeClass!.TypeArguments[0];
        if (SymbolExtensions.HasTypePart(
                condition,
                static part => part is IErrorTypeSymbol { CandidateReason: CandidateReason.Inaccessible }))
        {
            return null;
        }

        var withinGroup =
            Type.ContainingType is not null
            && FindInaccessible(condition, signature: false) is not null
            && PrivateConditionScopes.IsVisibleInside(condition, Type, SemanticModel.Compilation);
        var name = WriteType(
            condition,
            attribute.ApplicationSyntaxReference?.GetSyntax(CancellationToken) ?? site,
            runtime,
            insideDeclaringType: withinGroup,
            condition: true);
        if (name is not null && withinGroup)
        {
            foreach (var scope in PrivateConditionScopes.Read(condition))
            {
                (_privateConditions ??= []).Add((name, scope));
            }
        }
        return name;
    }

    public HashSet<SyntaxTree>? Dependencies { get; private set; }

    public void AddDependency(SyntaxTree tree) => (Dependencies ??= []).Add(tree);

    /// <summary>
    /// Records a call that C# binds to another step until the factories of the project exist.
    /// </summary>
    public void AddGuess(ExpressionSyntax call)
    {
        var callee = (call as InvocationExpressionSyntax)?.Expression ?? call;
        (_guesses ??= []).Add((callee as MemberAccessExpressionSyntax)?.Name ?? callee);
    }

    /// <summary>
    /// Reports whether C# takes the type of the expression or the variable from such a call.
    /// </summary>
    public bool IsGuess(SyntaxNode node)
        => _guesses is not null && UnboundValues.ReadsCall(SemanticModel, node, _guesses, CancellationToken);

    /// <summary>
    /// Reports whether the type of the expression comes from such a call outside of it, through a variable.
    /// </summary>
    public bool ReadsOuterGuess(ExpressionSyntax expression)
        => _guesses is not null
        && UnboundValues.ReadsCall(
            SemanticModel,
            expression,
            [.. _guesses.Where(call => !expression.Span.Contains(call.Span))],
            CancellationToken);

    /// <summary>
    /// Gets the type of the expression, or <c>null</c> when it is a guess.
    /// </summary>
    public ITypeSymbol? ReadType(ExpressionSyntax expression)
        => IsGuess(expression) ? null : Substitute(SemanticModel.GetTypeInfo(expression, CancellationToken).Type);

    public void UseModelFor(SyntaxNode node)
    {
        if (node.SyntaxTree != SemanticModel.SyntaxTree)
        {
            SemanticModel = SemanticModel.Compilation.GetSemanticModel(node.SyntaxTree);
        }
    }

    public TSyntax? Inspect<TSyntax>(ISyntaxInspector inspector, SyntaxNode node)
        where TSyntax : SyntaxInfo
        => inspector.TryHandle(Symbols, node, SemanticModel, CancellationToken, out var info) ? (TSyntax?)info : null;
}
