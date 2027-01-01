using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Generators;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analyzers;

internal sealed partial class CompositionErrorCheck
{
    private static readonly ConditionalWeakTable<
        Compilation,
        ConcurrentDictionary<(SyntaxTree, TextSpan), PlanEntry>
    > s_planSites = new();
    private Dictionary<IMethodSymbol, (HashSet<ITypeSymbol> Errors, bool CanCompare)>? _resultContracts;

    public bool CheckResultCall(InvocationExpressionSyntax call, List<Diagnostic> diagnostics)
    {
        var span = call.GetLocation().GetMappedLineSpan().Span;
        if (_sites.ResultCalls is not { } calls || !calls.TryGetValue(span, out var copies))
        {
            return false;
        }

        if (_model.GetSymbolInfo(call, _cancellationToken).Symbol is not IMethodSymbol method
            || !PrivateResultMethods.IsCandidate(method, _owner, _symbols)
            || copies.Any(copy => !SymbolEqualityComparer.Default.Equals(method, copy)))
        {
            diagnostics.Add(
                FoamDiagnosticBuilder
                    .Create(Errors.UnexpectedOperation, call.GetLocation())
                    .Step(_owner.TypeName())
                    .What(string.Format(CompositionErrorCheck_CheckResultCall_ChangedBinding, call))
                    .Guide(LeafOutcomeAnalyzer_ReportHelperError_Guide)
                    .BuildDiagnostic());
            return true;
        }

        var definition = method.OriginalDefinition;
        var contracts = _resultContracts ??= [with(SymbolEqualityComparer.Default)];
        if (!contracts.TryGetValue(definition, out var contract))
        {
            contracts.Add(definition, contract = ReadResultContract(definition));
        }

        // Compare the errors before recovery; the operation's error union may have mapped or handled them.
        var expected = _sites.ResultErrors is { } errors && errors.TryGetValue(span, out var tags) ? tags : [];
        var (actual, canCompare) = contract;
        if (actual.Any(error => !expected.Any(tag => SymbolExtensions.HaveSameRuntimeErrorType(error, tag))))
        {
            diagnostics.Add(
                FoamDiagnosticBuilder
                    .Create(Errors.UnexpectedOperation, call.GetLocation())
                    .Step(_owner.TypeName())
                    .What(
                        string.Format(
                            LeafOutcomeAnalyzer_ReportHelperError_What,
                            DiagnosticSource.Quote(call),
                            _owner.TypeName()))
                    .Guide(LeafOutcomeAnalyzer_ReportHelperError_Guide)
                    .BuildDiagnostic());
        }
        else if (canCompare
            && expected.Any(tag => !actual.Any(error => SymbolExtensions.HaveSameRuntimeErrorType(error, tag))))
        {
            diagnostics.Add(
                FoamDiagnosticBuilder
                    .Create(Errors.UnexpectedOperation, call.GetLocation())
                    .Step(_owner.TypeName())
                    .What(string.Format(CompositionErrorCheck_CheckResultCall_ChangedErrors, call))
                    .Guide(LeafOutcomeAnalyzer_ReportHelperError_Guide)
                    .BuildDiagnostic());
        }
        return true;
    }

    private (HashSet<ITypeSymbol> Errors, bool CanCompare) ReadResultContract(IMethodSymbol method)
    {
        if (PrivateResultMethods.FindBody(method, _cancellationToken) is not { } declaration)
        {
            return ([], false);
        }

        var actual = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var canCompare = true;
        foreach (
            var outcome in BoundLeafOutcomes.Read(_model, declaration, contract: null, _symbols, _cancellationToken))
        {
            if (outcome.Kind == BoundLeafOutcomes.OutcomeKind.Valid)
            {
                if (outcome.Method is { Name: "Error" } fail)
                {
                    actual.Add(fail.TypeArguments[0]);
                }
            }
            else
            {
                canCompare = false;
            }
        }
        return (actual, canCompare);
    }

    public IEnumerable<Diagnostic> CheckResultOutcomes(MethodDeclarationSyntax execute)
    {
        foreach (var (declaration, site) in ReadResultSites(_model, execute, _owner, _symbols, _cancellationToken))
        {
            if (site is not { } outcome)
            {
                yield return UnclearOutcome(declaration, declaration.Identifier.ValueText);
            }
            else if (outcome.Kind == BoundLeafOutcomes.OutcomeKind.NonConcreteError
                && outcome.Expression is InvocationExpressionSyntax failure)
            {
                var error =
                    SymbolExtensions.FindFailureType(outcome.Site.Model, failure, _cancellationToken)
                    ?? outcome.Method!.TypeArguments[0];
                yield return ErrorTypeDiagnostic
                    .At(failure.GetLocation(), _owner.TypeName(), failure.ToString(), error.ToDisplayString(), null)
                    .BuildDiagnostic();
            }
            else if (outcome.Kind != BoundLeafOutcomes.OutcomeKind.Valid)
            {
                yield return UnclearOutcome(outcome.Expression, outcome.Site.Declaration.Identifier.ValueText);
            }
        }
    }

    public static IEnumerable<BoundLeafOutcomes.Outcome> ReadResultOutcomes(
        SemanticModel model,
        MethodDeclarationSyntax execute,
        INamedTypeSymbol owner,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
        => ReadResultSites(model, execute, owner, symbols, cancellationToken)
            .Select(static site => site.Outcome)
            .OfType<BoundLeafOutcomes.Outcome>();

    private static IEnumerable<(
        MethodDeclarationSyntax Declaration,
        BoundLeafOutcomes.Outcome? Outcome)> ReadResultSites(
        SemanticModel model,
        MethodDeclarationSyntax execute,
        INamedTypeSymbol owner,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        // One operation owns the diagnostics for helpers reached from any of its plans.
        var methods = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        var returned = new HashSet<(SyntaxTree, TextSpan)>();
        foreach (var (syntax, plan) in Plans())
        {
            if (ReadPlanSites(model.Compilation, syntax, owner, plan, cancellationToken).ResultCalls is not { } calls)
            {
                continue;
            }
            foreach (var copy in calls.Values.SelectMany(static copies => copies))
            {
                if (copy is null
                    || !PrivateResultMethods.IsCandidate(copy, owner, symbols)
                    || !methods.Add(copy.OriginalDefinition))
                {
                    continue;
                }
                if (PrivateResultMethods.FindBody(copy, cancellationToken) is not { } declaration)
                {
                    if (copy.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken)
                        is MethodDeclarationSyntax unimplemented)
                    {
                        yield return (unimplemented, null);
                    }
                    continue;
                }
                foreach (
                    var outcome in BoundLeafOutcomes.Read(
                        model,
                        declaration,
                        contract: null,
                        symbols,
                        cancellationToken))
                {
                    if (returned.Add((outcome.Expression.SyntaxTree, outcome.Expression.Span)))
                    {
                        yield return (declaration, outcome);
                    }
                }
            }
        }

        IEnumerable<(MethodDeclarationSyntax Syntax, SyntaxTree Plan)> Plans()
        {
            if (CompositionFactoryCheck.FindPlanTree(owner) is { } root)
            {
                yield return (execute, root);
            }
            foreach (var member in owner.GetMembers().OfType<IMethodSymbol>())
            {
                if (member.Name != "Execute"
                    && member.ReturnType.IsDefinition(symbols.Step)
                    && PrivateCompositions.FindGeneratedType(owner, member.Name, cancellationToken) is { } generated
                    && CompositionFactoryCheck.FindPlanTree(generated) is { } plan
                    && member.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken)
                        is MethodDeclarationSyntax syntax)
                {
                    yield return (syntax, plan);
                }
            }
        }
    }

    private Diagnostic UnclearOutcome(SyntaxNode site, string method)
        => FoamDiagnosticBuilder
            .Create(Errors.UnexpectedOperation, site.GetLocation())
            .Step(_owner.TypeName())
            .What(string.Format(CompositionErrorCheck_UnclearOutcome_What, method, DiagnosticSource.Quote(site)))
            .Guide(CompositionErrorCheck_UnclearOutcome_Guide)
            .BuildDiagnostic();

    private static PlanSites ReadPlanSites(
        Compilation compilation,
        MethodDeclarationSyntax syntax,
        INamedTypeSymbol owner,
        SyntaxTree? plan,
        CancellationToken cancellationToken)
        => s_planSites
            .GetValue(compilation, static _ => new())
            .GetOrAdd((syntax.SyntaxTree, syntax.Span), static _ => new())
            .Read(compilation, syntax, owner, plan, cancellationToken);

    private static PlanSites ReadSites(
        Compilation compilation,
        MethodDeclarationSyntax syntax,
        INamedTypeSymbol owner,
        SyntaxTree? plan,
        CancellationToken cancellationToken)
    {
        var path = PlanLowering.LineDirectiveFile(syntax.GetLocation().GetMappedLineSpan().Path);
        var copyPrefix =
            PrivateCompositionNames.HelperPrefix(syntax.Identifier.ValueText)
            + PrivateResultMethods.CopyOperation
            + "_";
        var sites = new PlanSites();
        SemanticModel? planModel = null;
        foreach (var member in owner.GetMembers())
        {
            if (member is not IMethodSymbol method)
            {
                continue;
            }

            var isCopy = method.Name.StartsWith(copyPrefix, StringComparison.Ordinal);
            var isWitness = method.Name.StartsWith(WitnessPrefix, StringComparison.Ordinal);
            if ((!isCopy && !isWitness)
                || method.DeclaringSyntaxReferences.FirstOrDefault() is not { } reference
                || reference.SyntaxTree == syntax.SyntaxTree
                || isCopy && reference.SyntaxTree != plan
                || reference.GetSyntax(cancellationToken) is not MethodDeclarationSyntax { Body: { } body }
                || isWitness && body.Statements.Count != 1
                || body.Statements.LastOrDefault() is not ReturnStatementSyntax { Expression: { } expression } statement
                || statement
                    .GetLeadingTrivia()
                    .Select(static trivia => trivia.GetStructure())
                    .OfType<LineSpanDirectiveTriviaSyntax>()
                    .FirstOrDefault(directive => directive.File.ValueText == path)
                    is not { ContainsDiagnostics: false } directive)
            {
                continue;
            }

            var span = new LinePositionSpan(Position(directive.Start), Position(directive.End, inclusiveEnd: true));
            if (isCopy)
            {
                planModel ??= CompositionFactoryCheck.GetPlanModel(compilation, plan!);
                Add(
                    sites.ResultCalls ??= [],
                    span,
                    planModel.GetSymbolInfo(expression, cancellationToken).Symbol as IMethodSymbol);
                continue;
            }

            var separator = method.Name.IndexOf('_', WitnessPrefix.Length);
            if (separator >= 0)
            {
                var kind = method.Name.Substring(WitnessPrefix.Length, separator - WitnessPrefix.Length);
                if (kind == PrivateResultMethods.ErrorWitness)
                {
                    if (reference.SyntaxTree == plan)
                    {
                        Add(sites.ResultErrors ??= [], span, method.ReturnType);
                    }
                }
                else
                {
                    sites.ErrorTypes[(kind, span)] = method.ReturnType;
                }
            }
        }
        return sites;

        static void Add<T>(Dictionary<LinePositionSpan, List<T>> sites, LinePositionSpan span, T item)
        {
            if (!sites.TryGetValue(span, out var entries))
            {
                sites.Add(span, entries = []);
            }
            entries.Add(item);
        }
    }

    private sealed class PlanEntry
    {
        private readonly object _sync = new();
        private PlanSites? _sites;

        public PlanSites Read(
            Compilation compilation,
            MethodDeclarationSyntax syntax,
            INamedTypeSymbol owner,
            SyntaxTree? plan,
            CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                return _sites ??= ReadSites(compilation, syntax, owner, plan, cancellationToken);
            }
        }
    }

    private sealed class PlanSites
    {
        public Dictionary<(string Kind, LinePositionSpan Span), ITypeSymbol> ErrorTypes { get; } = [];
        public Dictionary<LinePositionSpan, List<IMethodSymbol?>>? ResultCalls { get; set; }
        public Dictionary<LinePositionSpan, List<ITypeSymbol>>? ResultErrors { get; set; }
    }
}
