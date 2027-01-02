using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Foam.Analyzers.Binding;
using Foam.Analyzers.FileBuilders;
using Foam.Analyzers.Generators;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Checks authored calls and query copies against the code used by the emitted plan.
/// </summary>
internal sealed class CompositionFactoryCheck
{
    private static readonly ConditionalWeakTable<
        Compilation,
        ConditionalWeakTable<SyntaxTree, SemanticModel>
    > s_planModels = new();
    private readonly Dictionary<LinePositionSpan, ITypeSymbol?> _targets = [];
    private readonly HashSet<string>? _unmappedFactories;
    private readonly SemanticModel _model;
    private readonly CancellationToken _cancellationToken;
    private readonly KnownTypeSymbols _symbols;
    private readonly MethodDeclarationSyntax _syntax;
    private readonly INamedTypeSymbol _owner;
    private readonly string _helperPrefix;
    private readonly HashSet<string>? _reportedBindingErrors;
    private readonly List<TextSpan>? _rejectedExpressions;
    private ILookup<(string Path, LinePositionSpan Span), QueryExpressionSyntax>? _copiedQueries;
    private HashSet<(string Path, LinePosition Start)>? _copiedResultUses;
    private bool _hasUnmappedResultUse;
    private TextSpan[]? _compilerErrors;
    private int _firstChangedValue = int.MaxValue;
    private ImmutableArray<BranchTypeCheck.Hint> _branchHints;

    public CompositionFactoryCheck(
        SemanticModel model,
        MethodDeclarationSyntax syntax,
        INamedTypeSymbol owner,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        _model = model;
        _cancellationToken = cancellationToken;
        _symbols = symbols;
        _syntax = syntax;
        _owner = owner;
        var authoredTree = syntax.SyntaxTree;
        var path = PlanLowering.LineDirectiveFile(syntax.GetLocation().GetMappedLineSpan().Path);
        var planOwner =
            syntax.Identifier.ValueText == "Execute"
                ? owner
                : PrivateCompositions.FindGeneratedType(
                    owner,
                    syntax.Identifier.ValueText,
                    cancellationToken,
                    includeRejected: true);
        PlanOwner = planOwner ?? owner;
        _helperPrefix = PrivateCompositionNames.HelperPrefix(syntax.Identifier.ValueText);
        PlanTree = planOwner is null ? null : FindPlanTree(planOwner);
        if (PlanTree is null && planOwner is not null)
        {
            var expressionPrefix = RejectedPlanFileBuilder.RejectedExpressionPrefix(authoredTree.FilePath);
            var declarations = SymbolEqualityComparer.Default.Equals(planOwner, owner)
                ? owner.GetTypeMembers("__FoamPlanHolder").SelectMany(static type => type.DeclaringSyntaxReferences)
                : planOwner.DeclaringSyntaxReferences.AsEnumerable();
            foreach (var reference in declarations)
            {
                if (GeneratedTree.IsFromFoam(reference.SyntaxTree, "Foam.RejectedPlan.", cancellationToken))
                {
                    foreach (var line in reference.SyntaxTree.GetText(cancellationToken).Lines)
                    {
                        var text = line.ToString();
                        if (text.StartsWith(RejectedPlanFileBuilder.BindingErrorPrefix, StringComparison.Ordinal))
                        {
                            (_reportedBindingErrors ??= [with(StringComparer.Ordinal)]).Add(text);
                        }
                        else if (text.StartsWith(expressionPrefix, StringComparison.Ordinal))
                        {
                            var coordinates = text.Substring(expressionPrefix.Length).Split(' ');
                            if (coordinates.Length == 2
                                && int.TryParse(coordinates[0], out var start)
                                && int.TryParse(coordinates[1], out var count)
                                && start >= 0
                                && count >= 0
                                && start <= authoredTree.Length - count)
                            {
                                (_rejectedExpressions ??= []).Add(new(start, count));
                            }
                        }
                    }
                }
            }
        }
        var authored = syntax.TypeParameterList is null
            ? null
            : model.GetDeclaredSymbol(syntax, cancellationToken) as IMethodSymbol;
        foreach (var member in owner.GetMembers())
        {
            if (member is not IMethodSymbol method
                || !method.Name.StartsWith(_helperPrefix + "Call_", StringComparison.Ordinal)
                || (
                    !method.ReturnType.HasAttribute(symbols.StepContractAttribute)
                    && !IsPrivateTarget(method.ReturnType))
                || method.DeclaringSyntaxReferences.FirstOrDefault() is not { } reference
                || reference.SyntaxTree == authoredTree
                || reference.GetSyntax(cancellationToken)
                    is not MethodDeclarationSyntax { Body.Statements: { } statements }
                || statements.Count != 1
                    && SymbolEqualityComparer.Default.Equals(PlanOwner, owner)
                    && !IsPrivateTarget(method.ReturnType)
                || statements.LastOrDefault() is not ReturnStatementSyntax statement)
            {
                continue;
            }
            var directive = statement
                .GetLeadingTrivia()
                .Select(static trivia => trivia.GetStructure())
                .OfType<LineSpanDirectiveTriviaSyntax>()
                .FirstOrDefault();
            if (directive is { ContainsDiagnostics: false })
            {
                var span = new LinePositionSpan(Position(directive.Start), Position(directive.End, inclusiveEnd: true));
                if (directive.File.ValueText == path)
                {
                    var type = method.ReturnType;
                    if (authored is not null && authored.Arity == method.Arity)
                    {
                        var constructed = method.Construct(authored.TypeParameters.Cast<ITypeSymbol>().ToArray());
                        type = new MethodTypeArguments(model.Compilation, constructed).Apply(type);
                    }
                    _targets[span] = type;
                }
                else if (reference.SyntaxTree == PlanTree && !_targets.ContainsKey(span))
                {
                    // The coordinates still locate the call, but the witness cannot be trusted.
                    _targets[span] = null;
                }
            }
            else if (reference.SyntaxTree == PlanTree)
            {
                // Without coordinates, use the factory name rather than rejecting unrelated calls.
                (_unmappedFactories ??= [with(StringComparer.Ordinal)]).Add(method.ReturnType.Name);
            }
        }
    }

    /// <summary>
    /// The generated file with the plan, or <c>null</c> when the composition has none.
    /// </summary>
    public SyntaxTree? PlanTree { get; }

    public INamedTypeSymbol PlanOwner { get; }

    private bool IsPrivateTarget(ITypeSymbol? type)
        => type is INamedTypeSymbol { ContainingType: { } owner } nested
        && SymbolEqualityComparer.Default.Equals(owner, _owner)
        && nested.DeclaringSyntaxReferences.Any(reference =>
            GeneratedTree.IsFromFoam(reference.SyntaxTree, PrivateCompositions.PlanHintPrefix, _cancellationToken)
        );

    public bool BindsPrivateComposition(ExpressionSyntax expression, IMethodSymbol method)
    {
        var target = expression is InvocationExpressionSyntax invocation ? invocation.Expression : expression;
        if (!PrivateCompositions.IsCandidate(method, _owner, _symbols)
            || !method.IsStatic
                && target is MemberAccessExpressionSyntax { Expression: var receiver }
                && SymbolExtensions.Unwrap(receiver) is not ThisExpressionSyntax)
        {
            return false;
        }
        if (ExpectedTarget(expression) is { } expected)
        {
            return expected is INamedTypeSymbol nested
                && IsPrivateTarget(nested)
                && nested.Name == PrivateCompositionNames.Type(method.Name)
                && Enumerable.SequenceEqual(nested.TypeArguments, method.TypeArguments, SymbolEqualityComparer.Default);
        }

        // A rejected plan has no call copies. Do not add a mismatch to its existing error.
        return PlanTree is null
            && (
                SymbolEqualityComparer.Default.Equals(PlanOwner, _owner)
                    ? _owner.GetTypeMembers("__FoamPlanHolder").Any(IsRejected) || HasInvalidRecordShape()
                    : IsRejected(PlanOwner))
            && new PlanPositionCheck(_model, _syntax, _symbols, _cancellationToken).Contains(expression);

        bool IsRejected(INamedTypeSymbol type)
            => type.DeclaringSyntaxReferences.Any(reference =>
                GeneratedTree.IsFromFoam(reference.SyntaxTree, "Foam.RejectedPlan.", _cancellationToken)
            );
    }

    private bool HasInvalidRecordShape()
        => _owner
            .GetAttributes()
            .Any(attribute =>
                attribute.AttributeClass.IsDefinition(_symbols.StepAttribute)
                && attribute.ApplicationSyntaxReference?.GetSyntax(_cancellationToken).Parent?.Parent
                    is RecordDeclarationSyntax declaration
                && !DeclarationInspector.HasSupportedRecordShape(_owner, declaration)
            );

    public static SyntaxTree? FindPlanTree(INamedTypeSymbol owner)
        => owner
            .GetMembers("__FoamSharedPlan")
            .OfType<IPropertySymbol>()
            .FirstOrDefault()
            ?.DeclaringSyntaxReferences.FirstOrDefault()
            ?.SyntaxTree;

    public static SemanticModel GetPlanModel(Compilation compilation, SyntaxTree plan)
        => s_planModels
            .GetValue(compilation, static _ => new())
            .GetValue(plan, tree => compilation.GetSemanticModel(tree));

    public ImmutableArray<BranchTypeCheck.Hint> BranchHints
        => PlanTree is null ? []
        : _branchHints.IsDefault ? _branchHints = BranchTypeCheck.Find(_model, _syntax, _symbols, _cancellationToken)
        : _branchHints;

    public bool HasReportedBindingError(ExpressionSyntax site)
        => _reportedBindingErrors?.Contains(
            RejectedPlanFileBuilder.BindingErrorMarker(site.SyntaxTree.FilePath, site.SpanStart)) == true;

    public bool IsRejectedExpression(SyntaxNode site)
        => _rejectedExpressions?.Any(span => span.Contains(site.Span)) is true;

    public bool HasBranchHint(SyntaxNode site) => BranchTypeCheck.Covers(BranchHints, site.Span);

    public ITypeSymbol? ExpectedTarget(ExpressionSyntax expression)
        => _targets.TryGetValue(expression.GetLocation().GetMappedLineSpan().Span, out var expected) ? expected : null;

    public bool HasMismatch(ExpressionSyntax expression)
    {
        if (_targets.Count == 0
            || !_targets.TryGetValue(expression.GetLocation().GetMappedLineSpan().Span, out var expected))
        {
            var target = expression is InvocationExpressionSyntax call ? call.Expression : expression;
            return _unmappedFactories?.Contains(SymbolExtensions.NameOf(target)) is true;
        }
        if (expected is null)
        {
            return true;
        }
        return _model.GetSymbolInfo(expression, _cancellationToken).Symbol is not IMethodSymbol selected
            || (
                IsPrivateTarget(expected)
                    ? !BindsPrivateComposition(expression, selected)
                    : !IsFactory(selected, _model.Compilation, _symbols)
                        || !_model.Compilation.ClassifyCommonConversion(selected.ReturnType, expected).IsIdentity);
    }

    /// <summary>
    /// Reads whether C# reports an error for the node or before it in the composition. An earlier error, such as one in
    /// an earlier clause of a query, can leave the node without a symbol and without an error of its own.
    /// </summary>
    public bool HasCompilerErrorBefore(SyntaxNode node) => CompilerErrors.Any(error => error.Start < node.Span.End);

    public bool HasCompilerErrorIn(SyntaxNode node) => CompilerErrors.Any(node.Span.Contains);

    private TextSpan[] CompilerErrors
        => _compilerErrors ??= _model
            .GetDiagnostics(_syntax.Span, _cancellationToken)
            .Where(static diagnostic => diagnostic.DefaultSeverity == DiagnosticSeverity.Error)
            .Select(static diagnostic => diagnostic.Location.SourceSpan)
            .ToArray();

    /// <summary>
    /// Records a value that is reported because generated code changed its type.
    /// </summary>
    public void AddChangedValue(SyntaxNode value) => _firstChangedValue = Math.Min(_firstChangedValue, value.SpanStart);

    /// <summary>
    /// Reads whether a reported value is in the node or before it. The value can change what C# selects for the node, so
    /// the node needs no report of its own.
    /// </summary>
    public bool HasChangedValueBefore(SyntaxNode node) => _firstChangedValue < node.Span.End;

    public bool HasCopiedResultUse(SyntaxNode site, Func<IOperation, SyntaxNode?> findResultUse)
    {
        ReadCopiedResultUses(findResultUse);
        var authored = site.GetLocation().GetMappedLineSpan();
        return _copiedResultUses?.Contains((PlanLowering.LineDirectiveFile(authored.Path), authored.StartLinePosition))
            is true;
    }

    public bool HasUnmappedResultUse(Func<IOperation, SyntaxNode?> findResultUse)
    {
        ReadCopiedResultUses(findResultUse);
        return _hasUnmappedResultUse;
    }

    private void ReadCopiedResultUses(Func<IOperation, SyntaxNode?> findResultUse)
    {
        if (_copiedResultUses is not null || PlanTree is not { } plan)
        {
            return;
        }

        _copiedResultUses = [];
        var model = GetPlanModel(_model.Compilation, plan);
        foreach (var member in plan.GetRoot(_cancellationToken).DescendantNodes())
        {
            if (member is not (BaseMethodDeclarationSyntax or AccessorDeclarationSyntax or EqualsValueClauseSyntax)
                || OperationBinding.Read(model, member, _cancellationToken) is not { } body)
            {
                continue;
            }

            foreach (var operation in body.DescendantsAndSelf())
            {
                if (findResultUse(operation) is not { } site)
                {
                    continue;
                }

                var location = site.GetLocation().GetMappedLineSpan();
                if (location.HasMappedPath
                    && plan.GetLineVisibility(site.SpanStart, _cancellationToken) != LineVisibility.Hidden)
                {
                    _copiedResultUses.Add((location.Path, location.StartLinePosition));
                }
                else
                {
                    _hasUnmappedResultUse = true;
                }
            }
        }
    }

    public bool HasCopiedQuery(SelectClauseSyntax select)
    {
        if (PlanTree is not { } plan
            || select.Parent?.Parent is not QueryExpressionSyntax query)
        {
            return false;
        }

        var authored = query.GetLocation().GetMappedLineSpan();
        var site = (PlanLowering.LineDirectiveFile(authored.Path), authored.Span);
        var model = GetPlanModel(_model.Compilation, plan);
        _copiedQueries ??= ReadCopiedQueries(plan, model)
            .ToLookup(static copy =>
            {
                var location = copy.GetLocation().GetMappedLineSpan();
                return (location.Path, location.Span);
            });
        var copies = _copiedQueries[site];
        if (!copies.Any())
        {
            return false;
        }

        var text = query.ToString();
        var target = CompositionOperations.ReadQueryMethod(_model, query, _cancellationToken);
        return target is not null
            && copies.All(copy =>
                copy.ToString() == text
                && SymbolEqualityComparer.Default.Equals(
                    CompositionOperations.ReadQueryMethod(model, copy, _cancellationToken),
                    target)
            );
    }

    // Read only mapped copies that the walked plan calls. Lowering a query emits its clauses, not the whole query.
    private IEnumerable<QueryExpressionSyntax> ReadCopiedQueries(SyntaxTree plan, SemanticModel model)
    {
        var builders = PlanOwner
            .GetMembers("__FoamBuildNodes")
            .OfType<IMethodSymbol>()
            .Concat(
                PlanOwner.GetTypeMembers("__FoamPlanHolder").SelectMany(static holder => holder.StaticConstructors));
        var visited = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        foreach (var builder in builders)
        {
            var reference = builder.DeclaringSyntaxReferences.FirstOrDefault();
            if (reference?.SyntaxTree != plan)
            {
                continue;
            }

            foreach (
                var call in reference
                    .GetSyntax(_cancellationToken)
                    .DescendantNodes()
                    .OfType<InvocationExpressionSyntax>())
            {
                _cancellationToken.ThrowIfCancellationRequested();
                if (SymbolExtensions.NameOf(call.Expression)?.StartsWith(_helperPrefix, StringComparison.Ordinal)
                        != true
                    || model.GetSymbolInfo(call, _cancellationToken).Symbol is not IMethodSymbol helper
                    || !visited.Add(helper)
                    || helper.DeclaringSyntaxReferences.FirstOrDefault() is not { } declaration
                    || declaration.SyntaxTree != plan)
                {
                    continue;
                }

                foreach (
                    var query in declaration
                        .GetSyntax(_cancellationToken)
                        .DescendantNodes()
                        .OfType<QueryExpressionSyntax>())
                {
                    if (query.GetLocation().GetMappedLineSpan().HasMappedPath
                        && plan.GetLineVisibility(query.SpanStart, _cancellationToken) != LineVisibility.Hidden)
                    {
                        yield return query;
                    }
                }
            }
        }
    }

    public static bool IsFactory(IMethodSymbol method, Compilation compilation, KnownTypeSymbols symbols)
    {
        var definition = (method.ReducedFrom ?? method).OriginalDefinition;
        if (!definition.HasAttribute(symbols.StepFactoryAttribute)
            || definition.ReturnType is not INamedTypeSymbol { OriginalDefinition: { } record }
            || !record.HasAttribute(symbols.StepContractAttribute))
        {
            return false;
        }
        var declaring = definition.ContainingType;
        var container = declaring is { IsExtension: true } ? declaring.ContainingType : declaring;
        var group = record.HasAttribute(symbols.StepAttribute) ? record.GetStepGroup() : null;
        var chained = definition.IsExtensionMethod && declaring is not { IsExtension: true };
        if (!definition.IsStatic
            || container is not { ContainingType: null }
            || (
                chained
                    ? !ImportedStepContracts.IsChainedFactoryContainer(container)
                        || group is not null && group.ChainClass != container.Name
                    : group?.FactoryClass != container.Name)
            || !SymbolEqualityComparer.Default.Equals(container.ContainingNamespace, record.ContainingNamespace)
            || !SymbolEqualityComparer.Default.Equals(container.ContainingAssembly, record.ContainingAssembly))
        {
            return false;
        }
        if (!SymbolEqualityComparer.Default.Equals(definition.ContainingAssembly, compilation.Assembly))
        {
            // The closed return symbol already includes the factory's substitution,
            // including any containing types. Imported wrappers need not mirror generated signatures.
            return true;
        }
        return record.Name == definition.Name
            && record.Arity == definition.Arity
            && record.HasAttribute(symbols.StepAttribute)
            && definition.DeclaringSyntaxReferences.FirstOrDefault() is { } declaration
            && record
                .GetAttributes()
                .Any(attribute =>
                    attribute.AttributeClass.IsDefinition(symbols.StepContractAttribute)
                    && attribute.ApplicationSyntaxReference?.SyntaxTree == declaration.SyntaxTree
                );
    }

    public static LinePosition Position(LineDirectivePositionSyntax position, bool inclusiveEnd = false)
        => new((int)position.Line.Value! - 1, (int)position.Character.Value! - (inclusiveEnd ? 0 : 1));
}
