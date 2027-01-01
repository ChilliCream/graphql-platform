using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Generators;
using Foam.Analyzers.Helpers;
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
    private HashSet<(SyntaxTree Tree, TextSpan Span)>? _reportedOutcomes;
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
            contracts.Add(definition, contract = ReadResultContract(definition, call, diagnostics));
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

    private (HashSet<ITypeSymbol> Errors, bool CanCompare) ReadResultContract(
        IMethodSymbol method,
        InvocationExpressionSyntax call,
        List<Diagnostic> diagnostics)
    {
        if (PrivateResultMethods.FindBody(method, _cancellationToken) is not { } declaration)
        {
            var site = method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(_cancellationToken) ?? call;
            diagnostics.Add(UnclearOutcome(site, method.Name));
            return ([], false);
        }

        var actual = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var canCompare = true;
        foreach (
            var outcome in BoundLeafOutcomes.Read(_model, declaration, contract: null, _symbols, _cancellationToken))
        {
            switch (outcome.Kind)
            {
                case BoundLeafOutcomes.OutcomeKind.Valid when outcome.Method is { Name: "Error" } fail:
                    actual.Add(fail.TypeArguments[0]);
                    break;
                case BoundLeafOutcomes.OutcomeKind.Valid:
                    break;
                case BoundLeafOutcomes.OutcomeKind.NonConcreteError:
                    canCompare = false;
                    if (ReportOnce(outcome.Expression) && outcome.Expression is InvocationExpressionSyntax failure)
                    {
                        var error =
                            SymbolExtensions.FindFailureType(outcome.Site.Model, failure, _cancellationToken)
                            ?? outcome.Method!.TypeArguments[0];
                        diagnostics.Add(
                            ErrorTypeDiagnostic
                                .At(
                                    failure.GetLocation(),
                                    _owner.TypeName(),
                                    failure.ToString(),
                                    error.ToDisplayString(),
                                    null)
                                .BuildDiagnostic());
                    }
                    break;
                default:
                    canCompare = false;
                    if (ReportOnce(outcome.Expression))
                    {
                        diagnostics.Add(
                            UnclearOutcome(outcome.Expression, outcome.Site.Declaration.Identifier.ValueText));
                    }
                    break;
            }
        }

        return (actual, canCompare);
    }

    public static IEnumerable<BoundLeafOutcomes.Outcome> ReadResultOutcomes(
        SemanticModel model,
        MethodDeclarationSyntax execute,
        INamedTypeSymbol owner,
        SyntaxTree? plan,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        if (plan is null
            || ReadPlanSites(model.Compilation, execute, owner, plan, cancellationToken).ResultCalls is not { } calls)
        {
            yield break;
        }

        var methods = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        var returned = new HashSet<(SyntaxTree, TextSpan)>();
        foreach (var copy in calls.Values.SelectMany(static copies => copies))
        {
            if (copy is null
                || !PrivateResultMethods.IsCandidate(copy, owner, symbols)
                || !methods.Add(copy.OriginalDefinition)
                || PrivateResultMethods.FindBody(copy, cancellationToken) is not { } declaration)
            {
                continue;
            }

            foreach (
                var outcome in BoundLeafOutcomes.Read(model, declaration, contract: null, symbols, cancellationToken))
            {
                if (returned.Add((outcome.Expression.SyntaxTree, outcome.Expression.Span)))
                {
                    yield return outcome;
                }
            }
        }
    }

    private bool ReportOnce(SyntaxNode site) => (_reportedOutcomes ??= []).Add((site.SyntaxTree, site.Span));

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
        const string copyPrefix = "Execute_" + PrivateResultMethods.CopyOperation + "_";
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
