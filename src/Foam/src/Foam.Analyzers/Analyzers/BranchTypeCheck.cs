using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using static Foam.Analyzers.AnalyzerResources;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Foam.Analyzers.Analyzers;

internal static class BranchTypeCheck
{
    private static readonly ConditionalWeakTable<
        Compilation,
        ConcurrentDictionary<(SyntaxTree, int), ImmutableArray<Hint>>
    > s_hints = new();

    public static ImmutableArray<Hint> Find(
        SemanticModel model,
        MethodDeclarationSyntax method,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
        => s_hints
            .GetOrCreateValue(model.Compilation)
            .GetOrAdd((method.SyntaxTree, method.SpanStart), _ => FindCore(model, method, symbols, cancellationToken));

    public static bool Covers(ImmutableArray<Hint> hints, TextSpan site)
    {
        foreach (var hint in hints)
        {
            if (hint.Branch.Contains(site) || site.Contains(hint.Branch))
            {
                return true;
            }
        }
        return false;
    }

    public static void Report(SyntaxNodeAnalysisContext context, INamedTypeSymbol owner, ImmutableArray<Hint> hints)
    {
        foreach (var hint in hints)
        {
            context.ReportDiagnostic(
                FoamDiagnosticBuilder
                    .Create(Errors.MissingOk, context.Node.SyntaxTree.GetLocation(hint.Arm))
                    .Step(owner.TypeName())
                    .What(string.Format(BranchTypeCheck_Report_What, hint.Step, hint.Other, owner))
                    .FixWithMessage(hint.Replacement, string.Format(BranchTypeCheck_Report_Fix, hint.Replacement))
                    .BuildDiagnostic());
        }
    }

    private static ImmutableArray<Hint> FindCore(
        SemanticModel model,
        MethodDeclarationSyntax method,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        List<ExpressionSyntax>? branches = null;
        foreach (var node in method.DescendantNodes())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node is ExpressionSyntax branch
                && branch is ConditionalExpressionSyntax or SwitchExpressionSyntax
                && !IsNestedArm(branch)
                && !branch.ContainsDiagnostics)
            {
                (branches ??= []).Add(branch);
            }
        }
        if (branches is null)
        {
            return [];
        }

        var hints = ImmutableArray.CreateBuilder<Hint>();
        bool? hasCompilerError = null;
        foreach (
            var original in branches
                .OrderBy(static branch => branch.Span.End)
                .ThenBy(static branch => branch.Span.Length))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var branch = hints.Count == 0 ? original : method.GetCurrentNode(original)!;
            var info = model.GetTypeInfo(branch, cancellationToken);
            if (info.Type is not (null or IErrorTypeSymbol))
            {
                continue;
            }

            var arms = ReadArms(branch).ToArray();
            if (arms.Length < 2
                || info.ConvertedType is { } target and not IErrorTypeSymbol
                    && arms.All(arm => model.ClassifyConversion(arm, target).IsImplicit))
            {
                continue;
            }

            var steps = FindSteps(model, arms, symbols, cancellationToken);
            if (steps.Count == 0)
            {
                continue;
            }
            hasCompilerError ??= model
                .GetDiagnostics(method.Span, cancellationToken)
                .Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
            if (hasCompilerError is false)
            {
                break;
            }

            var diagnostics = ReadSiteDiagnostics(model, branch, cancellationToken);
            var tracked = hints.Count == 0 ? method.TrackNodes(branches) : method;
            var trackedBranch = tracked.GetCurrentNode(original)!;
            var trackedArms = tracked == method ? arms : ReadArms(trackedBranch).ToArray();
            foreach (var arm in steps)
            {
                var index = Array.IndexOf(arms, arm);
                var name = "Ok";
                var trial = TryWrap(trackedArms[index], name, out var needsQualification);
                if (needsQualification)
                {
                    name = "global::Foam.Flow.Ok";
                    trial = TryWrap(trackedArms[index], name, out _);
                }

                if (trial is { } accepted)
                {
                    var originalArms = ReadArms(original).ToArray();
                    var originalArm = originalArms[index];
                    hints.Add(
                        new(
                            original.Span,
                            originalArm.Span,
                            SingleLine(originalArm),
                            SingleLine(originalArms.First(other => other != originalArm)),
                            Wrap(originalArm, name).ToString()));
                    (model, method) = accepted;
                    symbols = KnownTypeSymbols.GetOrCreate(model.Compilation);
                    break;
                }
            }

            (SemanticModel, MethodDeclarationSyntax)? TryWrap(
                ExpressionSyntax arm,
                string target,
                out bool needsQualification)
                => TryWrapArm(
                    model,
                    method,
                    tracked,
                    trackedBranch,
                    arm,
                    target,
                    diagnostics,
                    cancellationToken,
                    out needsQualification);
        }
        return hints.ToImmutable();
    }

    private static List<ExpressionSyntax> FindSteps(
        SemanticModel model,
        ExpressionSyntax[] arms,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        ITypeSymbol? value = null;
        var steps = new List<ExpressionSyntax>();
        foreach (var arm in arms)
        {
            var type = model.GetTypeInfo(arm, cancellationToken).Type;
            if (type.IsDefinition(symbols.Failure)
                && model.GetSymbolInfo(arm, cancellationToken).Symbol is IMethodSymbol { Name: "Error" } error
                && error.ContainingType.IsDefinition(symbols.Flow))
            {
                continue;
            }
            if (type is null or IErrorTypeSymbol)
            {
                return [];
            }

            var step = type.IsDefinition(symbols.Step)
                ? (INamedTypeSymbol)type
                : type.AllInterfaces.FirstOrDefault(candidate => candidate.IsDefinition(symbols.Step));
            if (step is null
                || value is not null && !model.Compilation.ClassifyConversion(value, step.TypeArguments[0]).IsIdentity)
            {
                return [];
            }

            value = step.TypeArguments[0];
            if (!type.IsDefinition(symbols.Result) && !arm.ContainsDirectives)
            {
                steps.Add(arm);
            }
        }
        return steps;
    }

    private static (SemanticModel, MethodDeclarationSyntax)? TryWrapArm(
        SemanticModel model,
        MethodDeclarationSyntax method,
        MethodDeclarationSyntax tracked,
        ExpressionSyntax branch,
        ExpressionSyntax arm,
        string target,
        Diagnostic[] originalDiagnostics,
        CancellationToken cancellationToken,
        out bool needsQualification)
    {
        var methodMark = new SyntaxAnnotation();
        var branchMark = new SyntaxAnnotation();
        var callMark = new SyntaxAnnotation();
        var call = Wrap(arm, target).WithTriviaFrom(arm).WithAdditionalAnnotations(callMark);
        var copy = branch.ReplaceNode(arm, call).WithAdditionalAnnotations(branchMark);
        var changed = tracked.ReplaceNode(branch, copy).WithAdditionalAnnotations(methodMark);
        var tree = method.SyntaxTree;
        var edited = tree.WithRootAndOptions(
            tree.GetRoot(cancellationToken).ReplaceNode(method, changed),
            tree.Options);
        var root = edited.GetRoot(cancellationToken);
        var editedMethod = (MethodDeclarationSyntax)root.GetAnnotatedNodes(methodMark).Single();
        var editedBranch = (ExpressionSyntax)root.GetAnnotatedNodes(branchMark).Single();
        var editedCall = (InvocationExpressionSyntax)root.GetAnnotatedNodes(callMark).Single();
        var compilation = model.Compilation.ReplaceSyntaxTree(tree, edited);
        var trialModel = compilation.GetSemanticModel(edited);
        var symbols = KnownTypeSymbols.GetOrCreate(compilation);
        needsQualification = !CompositionOperations.IsOkOfStep(
            trialModel.GetSymbolInfo(editedCall, cancellationToken).Symbol as IMethodSymbol,
            symbols);
        if (needsQualification
            || trialModel.GetTypeInfo(editedBranch, cancellationToken).Type is null or IErrorTypeSymbol
            || ReadSiteDiagnostics(trialModel, editedBranch, cancellationToken).Any(IsIssue)
                && !LastFromBinds(trialModel, editedBranch, IsIssue, cancellationToken))
        {
            return null;
        }

        var positions = new PlanPositionCheck(trialModel, editedMethod, symbols, cancellationToken, ReadMethod);
        if (!positions.Contains(editedBranch)
            || FactoryBindingAnalyzer
                .ReadAuthoredPlanConversions(trialModel, editedMethod, symbols, positions, cancellationToken)
                .Any())
        {
            return null;
        }
        return (trialModel, editedMethod);

        bool IsIssue(Diagnostic diagnostic)
        {
            if (diagnostic.Severity == DiagnosticSeverity.Error)
            {
                return true;
            }

            var span = diagnostic.Location.SourceSpan;
            // Rebinding the consumer can uncover a dereference in the unchanged step arguments.
            if (diagnostic.Id == "CS8602"
                && editedCall.ArgumentList.Arguments[0].Expression is InvocationExpressionSyntax step
                && step.ArgumentList.Span.Contains(span))
            {
                return false;
            }

            var prior = TextSpan.FromBounds(BeforeWrap(span.Start), BeforeWrap(span.End));
            return !originalDiagnostics.Any(original =>
                original.Location.SourceSpan == prior
                && original.Id == diagnostic.Id
                && original.GetMessage() == diagnostic.GetMessage()
            );
        }

        int BeforeWrap(int position)
        {
            var offset = Math.Min(target.Length + 1, Math.Max(0, position - editedCall.SpanStart));
            return position - offset - (position >= editedCall.Span.End ? 1 : 0);
        }

        IMethodSymbol? ReadMethod(ExpressionSyntax expression)
        {
            var binding = trialModel.GetSymbolInfo(expression, cancellationToken);
            if (binding.Symbol is IMethodSymbol methodSymbol)
            {
                return methodSymbol;
            }

            // A later continuation can still fail inference after an earlier one has rebound.
            if (binding.CandidateReason == CandidateReason.OverloadResolutionFailure
                && !binding.CandidateSymbols.IsEmpty
                && binding.CandidateSymbols.All(symbol =>
                    symbol is IMethodSymbol method && PlanPositionCheck.IsFrameworkOperation(method, symbols)
                ))
            {
                return (IMethodSymbol)binding.CandidateSymbols[0];
            }
            return null;
        }
    }

    private static InvocationExpressionSyntax Wrap(ExpressionSyntax arm, string target)
        => InvocationExpression(
            ParseExpression(target),
            ArgumentList(SingletonSeparatedList(Argument(arm.WithoutTrivia()))));

    private static bool LastFromBinds(
        SemanticModel model,
        ExpressionSyntax branch,
        Func<Diagnostic, bool> isIssue,
        CancellationToken cancellationToken)
    {
        if (Consumer(branch)
                is not FromClauseSyntax
                {
                    Parent: QueryBodySyntax { SelectOrGroup: SelectClauseSyntax select } body
                } from
            || body.Clauses.Last() != from
            || model.GetTypeInfo(select.Expression, cancellationToken).Type is not (null or IErrorTypeSymbol))
        {
            return false;
        }

        // C# binds the last from and select as one call, so an untyped selection can put its error on the from.
        var marker = new SyntaxAnnotation();
        var neutral = body.WithClauses(body.Clauses.Replace(from, from.WithAdditionalAnnotations(marker)))
            .WithSelectOrGroup(select.WithExpression(IdentifierName(from.Identifier)));
        var tree = model.SyntaxTree;
        var edited = tree.WithRootAndOptions(tree.GetRoot(cancellationToken).ReplaceNode(body, neutral), tree.Options);
        var core = (FromClauseSyntax)edited.GetRoot(cancellationToken).GetAnnotatedNodes(marker).Single();
        var isolated = model.Compilation.ReplaceSyntaxTree(tree, edited).GetSemanticModel(edited);
        return !ReadSiteDiagnostics(isolated, core.Expression, cancellationToken).Any(isIssue);
    }

    private static SyntaxNode Consumer(ExpressionSyntax branch)
        => branch
            .Ancestors()
            .First(static node =>
                node
                    is QueryClauseSyntax
                        or SelectOrGroupClauseSyntax
                        or InvocationExpressionSyntax
                        or BaseObjectCreationExpressionSyntax
                        or ConditionalExpressionSyntax
                        or SwitchExpressionArmSyntax
                        or StatementSyntax
                        or ArrowExpressionClauseSyntax
                        or MethodDeclarationSyntax
            );

    private static Diagnostic[] ReadSiteDiagnostics(
        SemanticModel model,
        ExpressionSyntax branch,
        CancellationToken cancellationToken)
    {
        var parent = Consumer(branch);
        var span = parent switch
        {
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } call
                when branch.SpanStart >= member.Name.SpanStart => TextSpan.FromBounds(
                member.Name.SpanStart,
                call.Span.End),
            QueryClauseSyntax
            or SelectOrGroupClauseSyntax
            or InvocationExpressionSyntax
            or BaseObjectCreationExpressionSyntax => parent.Span,
            _ => branch.Span
        };
        var scope = parent is InvocationExpressionSyntax ? parent.Span : span;
        return model
            .GetDiagnostics(scope, cancellationToken)
            .Where(diagnostic =>
                diagnostic.Severity >= DiagnosticSeverity.Warning
                && (span.Contains(diagnostic.Location.SourceSpan) || scope == diagnostic.Location.SourceSpan)
            )
            .ToArray();
    }

    private static IEnumerable<ExpressionSyntax> ReadArms(ExpressionSyntax expression)
    {
        expression = Unwrap(expression);
        switch (expression)
        {
            case ConditionalExpressionSyntax branch:
                return ReadArms(branch.WhenTrue).Concat(ReadArms(branch.WhenFalse));
            case SwitchExpressionSyntax match:
                return match.Arms.SelectMany(static arm => ReadArms(arm.Expression));
            case ThrowExpressionSyntax:
                return [];
            default:
                return [expression];
        }
    }

    private static ExpressionSyntax Unwrap(ExpressionSyntax expression)
    {
        while (true)
        {
            expression = SymbolExtensions.Unwrap(expression);
            if (expression is not PostfixUnaryExpressionSyntax suppression
                || !suppression.IsKind(SyntaxKind.SuppressNullableWarningExpression))
            {
                return expression;
            }
            expression = suppression.Operand;
        }
    }

    private static bool IsNestedArm(ExpressionSyntax branch)
    {
        while (
            branch.Parent is ParenthesizedExpressionSyntax
            || branch.Parent.IsKind(SyntaxKind.SuppressNullableWarningExpression)
        )
        {
            branch = (ExpressionSyntax)branch.Parent;
        }
        return branch.Parent is SwitchExpressionArmSyntax arm && arm.Expression == branch
            || branch.Parent is ConditionalExpressionSyntax conditional && conditional.Condition != branch;
    }

    private static string SingleLine(SyntaxNode node) => FoamMessage.SingleLine(node.ToString());

    internal readonly record struct Hint(TextSpan Branch, TextSpan Arm, string Step, string Other, string Replacement);
}
