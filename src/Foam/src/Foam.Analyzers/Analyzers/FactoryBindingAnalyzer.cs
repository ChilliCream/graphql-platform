using System.Collections.Immutable;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Checks final operation, factory and per-site error bindings against the plan.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FactoryBindingAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
    [Errors.UnexpectedOperation, Errors.UnknownErrorType];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(
            GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterCompilationStartAction(static start =>
        {
            var symbols = KnownTypeSymbols.GetOrCreate(start.Compilation);
            if (symbols.StepMarker is { } marker)
            {
                start.RegisterSyntaxNodeAction(
                    context => AnalyzeMethod(context, symbols, marker),
                    SyntaxKind.MethodDeclaration);
            }
        });
    }

    private static void AnalyzeMethod(
        SyntaxNodeAnalysisContext context,
        KnownTypeSymbols symbols,
        INamedTypeSymbol marker)
    {
        if (StepExecution.FindMethod(context, marker) is not { } method)
        {
            return;
        }

        var syntax = (MethodDeclarationSyntax)context.Node;
        if (StepExecution.IsComposition(context, method, symbols))
        {
            CheckComposition(context, syntax, symbols, marker, method.ContainingType);
        }
        else if (StepExecution.FindLeafContract(method, symbols) is { } contract)
        {
            CheckLeafBindings(context, syntax, contract, symbols);
        }
    }

    private static void CheckLeafBindings(
        SyntaxNodeAnalysisContext context,
        MethodDeclarationSyntax syntax,
        AttributeData contract,
        KnownTypeSymbols symbols)
    {
        var errors = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var expected = ErrorNames(
            contract.ConstructorArguments[0].Values.Select(static item => item.Value).OfType<ITypeSymbol>());
        var canCompare = true;
        foreach (var outcome in BoundLeafOutcomes.Read(context, contract, symbols))
        {
            switch (outcome.Kind)
            {
                case BoundLeafOutcomes.OutcomeKind.Valid:
                    if (outcome.Method is { Name: "Error" } method)
                    {
                        errors.Add(method.TypeArguments[0]);
                    }
                    break;
                case BoundLeafOutcomes.OutcomeKind.Foreign:
                    if (outcome is { Expression: InvocationExpressionSyntax call, Method: { } target })
                    {
                        ReportUnexpected(
                            context,
                            call.Expression.GetLocation(),
                            call.ToString(),
                            target.ToDisplayString(),
                            $"Foam.Flow.{target.Name}");
                    }
                    canCompare = false;
                    break;
                case BoundLeafOutcomes.OutcomeKind.NonConcreteError:
                    context.ReportDiagnostic(
                        ErrorTypeDiagnostic
                            .At(
                                outcome.Expression.GetLocation(),
                                StepName(context),
                                outcome.Expression.ToString(),
                                outcome.Method?.TypeArguments[0].ToDisplayString(),
                                expected)
                            .BuildDiagnostic());
                    canCompare = false;
                    break;
                default:
                    canCompare = false;
                    break;
            }
        }
        if (canCompare && !MatchesRuntimeErrors(errors, contract.ConstructorArguments[0]))
        {
            context.ReportDiagnostic(
                ErrorTypeDiagnostic
                    .At(
                        syntax.Identifier.GetLocation(),
                        StepName(context),
                        syntax.Identifier.Text,
                        ErrorNames(errors),
                        expected)
                    .Guide("Use an explicit concrete error type at the failure that changes the declared error set.")
                    .BuildDiagnostic());
        }
    }

    private static string ErrorNames(IEnumerable<ITypeSymbol> errors)
    {
        var names = string.Join(
            ", ",
            errors.Select(static item => item.ToDisplayString()).OrderBy(static item => item, StringComparer.Ordinal));
        return names.Length == 0 ? "none" : names;
    }

    private static string StepName(SyntaxNodeAnalysisContext context)
        => ((IMethodSymbol)context.ContainingSymbol!).ContainingType.TypeName();

    private static void ReportUnexpected(
        SyntaxNodeAnalysisContext context,
        Location location,
        string call,
        string actual,
        string expected)
        => ReportUnexpected(context, location, call, $"C# selects '{actual}', not '{expected}'.");

    private static void ReportUnexpected(
        SyntaxNodeAnalysisContext context,
        Location location,
        string call,
        string found)
        => context.ReportDiagnostic(
            FoamDiagnosticBuilder
                .Create(Errors.UnexpectedOperation, location)
                .Step(StepName(context))
                .What($"'{call}' in '{StepName(context)}' binds to the wrong operation.")
                .Found(found)
                .Guide("Qualify the intended target.")
                .BuildDiagnostic());

    private static bool MatchesRuntimeErrors(HashSet<ITypeSymbol> errors, TypedConstant emittedErrors)
    {
        var emitted = emittedErrors.Values.Select(static tag => tag.Value).OfType<ITypeSymbol>();
        if (errors.SetEquals(emitted))
        {
            return true;
        }

        // Roslyn can distinguish different annotations on the same CLR tag.
        var tags = emitted.ToArray();
        return errors.All(error => tags.Any(tag => SymbolExtensions.HaveSameRuntimeErrorType(error, tag)))
            && tags.All(tag => errors.Any(error => SymbolExtensions.HaveSameRuntimeErrorType(tag, error)));
    }

    private static void CheckComposition(
        SyntaxNodeAnalysisContext context,
        MethodDeclarationSyntax syntax,
        KnownTypeSymbols symbols,
        INamedTypeSymbol marker,
        INamedTypeSymbol owner)
    {
        var foam = marker.ContainingAssembly;
        var factories = new CompositionFactoryCheck(
            context.SemanticModel,
            syntax,
            owner,
            symbols,
            context.CancellationToken);
        var errors = new CompositionErrorCheck(
            context.SemanticModel,
            syntax,
            owner,
            symbols,
            context.CancellationToken);
        var checks = new BindingChecks(marker, factories, errors, symbols);
        var diagnostics = new List<Diagnostic>();
        foreach (var node in syntax.DescendantNodes())
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            switch (node)
            {
                case SelectClauseSyntax select:
                    CheckQueryMethod(
                        context,
                        select.SelectKeyword,
                        context.SemanticModel.GetSymbolInfo(select, context.CancellationToken),
                        foam,
                        symbols);
                    break;
                case QueryClauseSyntax clause:
                    var queryInfo = context.SemanticModel.GetQueryClauseInfo(clause, context.CancellationToken);
                    var keyword = clause.GetFirstToken();
                    CheckQueryMethod(context, keyword, queryInfo.OperationInfo, foam, symbols);
                    if (clause is FromClauseSyntax { Type: not null })
                    {
                        CheckQueryMethod(context, keyword, queryInfo.CastInfo, foam, symbols);
                    }
                    break;
                case InvocationExpressionSyntax call when !CheckFactory(context, call, factories):
                    CheckInvocation(context, call, checks, diagnostics);
                    break;
            }
        }
    }

    private static void ReportErrorBindings(SyntaxNodeAnalysisContext context, List<Diagnostic> diagnostics)
    {
        foreach (var diagnostic in diagnostics)
        {
            context.ReportDiagnostic(diagnostic);
        }
        diagnostics.Clear();
    }

    private static bool CheckFactory(
        SyntaxNodeAnalysisContext context,
        ExpressionSyntax expression,
        CompositionFactoryCheck factories)
    {
        if (!factories.HasMismatch(expression))
        {
            return false;
        }
        var target = expression is InvocationExpressionSyntax call ? call.Expression : expression;
        var info = context.SemanticModel.GetSymbolInfo(expression, context.CancellationToken);
        var actual = info.Symbol;
        var expected = factories.ExpectedTarget(expression);
        if (expected is not null && IsFactoryConstraintFailure(context, target, info, expected))
        {
            return true;
        }

        var actualName = actual?.ToDisplayString() ?? "no operation";
        var expectedName = expected?.ToDisplayString() ?? "the factory construction used in the plan";
        if (actual is not null
            && expected is not null
            && actualName == expectedName
            && FindExpectedFactory(context.Compilation, expected) is { } factory)
        {
            var format = SymbolDisplayFormat
                .FullyQualifiedFormat.WithMemberOptions(
                    SymbolDisplayMemberOptions.IncludeContainingType | SymbolDisplayMemberOptions.IncludeParameters)
                .WithParameterOptions(
                    SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeParamsRefOut);
            actualName = actual.ToDisplayString(format);
            var selected = actual is ITypeSymbol ? $"the type '{actualName}'" : $"'{actualName}'";
            ReportUnexpected(
                context,
                target.GetLocation(),
                expression.ToString(),
                $"C# selects {selected}, not the Foam factory '{factory.ToDisplayString(format)}'.");
        }
        else
        {
            ReportUnexpected(context, target.GetLocation(), expression.ToString(), actualName, expectedName);
        }

        return true;
    }

    private static bool IsFactoryConstraintFailure(
        SyntaxNodeAnalysisContext context,
        ExpressionSyntax target,
        SymbolInfo info,
        ITypeSymbol expected)
    {
        if (info is not { Symbol: null, CandidateReason: CandidateReason.OverloadResolutionFailure }
            || info.CandidateSymbols.Length != 1
            || info.CandidateSymbols[0] is not IMethodSymbol candidate
            || !SymbolEqualityComparer.Default.Equals(candidate.ReturnType, expected)
            || !CompositionFactoryCheck.IsFactory(
                candidate,
                context.Compilation,
                KnownTypeSymbols.GetOrCreate(context.Compilation)))
        {
            return false;
        }

        // C# already reports the constraint violation for this factory.
        return context
            .SemanticModel.GetDiagnostics(target.Span, context.CancellationToken)
            .Any(static diagnostic =>
                diagnostic.Severity == DiagnosticSeverity.Error && IsConstraintError(diagnostic.Id)
            );
    }

    private static bool IsConstraintError(string id)
        => id
            is "CS0310"
                or "CS0311"
                or "CS0312"
                or "CS0313"
                or "CS0314"
                or "CS0315"
                or "CS0452"
                or "CS0453"
                or "CS8377";

    private static IMethodSymbol? FindExpectedFactory(Compilation compilation, ITypeSymbol expected)
    {
        if (expected is not INamedTypeSymbol step)
        {
            return null;
        }

        // The witness records the result type. Name a factory only when that type identifies one.
        var symbols = KnownTypeSymbols.GetOrCreate(compilation);
        IMethodSymbol? match = null;
        foreach (var container in step.ContainingNamespace.GetTypeMembers("Steps", 0))
        {
            foreach (var member in container.GetMembers(step.Name))
            {
                if (member is not IMethodSymbol method
                    || method.Arity != step.Arity
                    || !CompositionFactoryCheck.IsFactory(method, compilation, symbols))
                {
                    continue;
                }

                var candidate = method.Arity == 0 ? method : method.Construct(step.TypeArguments.ToArray());
                if (SymbolEqualityComparer.Default.Equals(candidate.ReturnType, step))
                {
                    if (match is not null)
                    {
                        return null;
                    }

                    match = candidate;
                }
            }
        }

        return match;
    }

    private static void CheckInvocation(
        SyntaxNodeAnalysisContext context,
        InvocationExpressionSyntax call,
        BindingChecks checks,
        List<Diagnostic> diagnostics)
    {
        var (marker, factories, errors, symbols) = checks;
        var method = context.SemanticModel.GetSymbolInfo(call, context.CancellationToken).Symbol as IMethodSymbol;
        errors.CheckInvocation(call, method, marker.ContainingAssembly, diagnostics);
        ReportErrorBindings(context, diagnostics);
        if (method is null
            || CompositionOperations.IsHiddenExecution(context, call, method, marker, symbols))
        {
            return;
        }
        var name = method.Name;
        if (CompositionOperations.IsUnexpectedInvocation(context, call, method, marker, symbols))
        {
            ReportUnexpected(
                context,
                call.Expression.GetLocation(),
                call.ToString(),
                method.ToDisplayString(),
                $"Foam operation {name}");
            return;
        }
        if (CompositionOperations.IsFactory(method, symbols) || !CompositionOperations.IsFramework(method, marker))
        {
            return;
        }
        var args = call.ArgumentList.Arguments;
        if (CompositionOperationTable.Has(name, CompositionOperationFlags.Continuation)
            && args.Count == 1)
        {
            CheckMethodGroup(context, args[0].Expression, factories, symbols);
        }
    }

    private static void CheckQueryMethod(
        SyntaxNodeAnalysisContext context,
        SyntaxToken keyword,
        SymbolInfo info,
        IAssemblySymbol foam,
        KnownTypeSymbols symbols)
    {
        if (info.Symbol is IMethodSymbol method
            && !SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, foam)
            && (
                CompositionOperations.IsComputation(method.ReceiverType, symbols)
                || CompositionOperations.IsComputation(method.ReturnType, symbols)))
        {
            ReportUnexpected(
                context,
                keyword.GetLocation(),
                keyword.Parent?.ToString() ?? keyword.Text,
                method.ToDisplayString(),
                $"Foam query operation {method.Name}");
        }
    }

    private static void CheckMethodGroup(
        SyntaxNodeAnalysisContext context,
        ExpressionSyntax expression,
        CompositionFactoryCheck factories,
        KnownTypeSymbols symbols)
    {
        expression = SymbolExtensions.Unwrap(expression);
        if (expression is not (SimpleNameSyntax or MemberAccessExpressionSyntax)
            || CheckFactory(context, expression, factories))
        {
            return;
        }

        var method = context.SemanticModel.GetSymbolInfo(expression, context.CancellationToken).Symbol as IMethodSymbol;
        if (method is not null
            && !CompositionFactoryCheck.IsFactory(method, context.Compilation, symbols)
            && CompositionOperations.IsComputation(method.ReturnType, symbols))
        {
            ReportUnexpected(
                context,
                expression.GetLocation(),
                expression.ToString(),
                method.ToDisplayString(),
                $"the declared Foam factory for {method.Name}");
        }
    }

    private readonly record struct BindingChecks(
        INamedTypeSymbol Marker,
        CompositionFactoryCheck Factories,
        CompositionErrorCheck Errors,
        KnownTypeSymbols Symbols);
}
