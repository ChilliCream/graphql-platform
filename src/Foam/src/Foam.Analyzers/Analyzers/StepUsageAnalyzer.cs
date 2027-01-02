using System.Collections.Immutable;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Checks execution declarations, unexecuted work, direct execution, discarded values and hidden names in steps,
/// methods outside steps that call themselves instead of a factory, and proofs outside steps that have no effect.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class StepUsageAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableArray<OperationKind> s_resultUseKinds =
    [
        OperationKind.Invocation,
        OperationKind.Conversion,
        OperationKind.Coalesce,
        OperationKind.CompoundAssignment,
        OperationKind.MethodReference,
        OperationKind.Spread,
        OperationKind.Loop,
        OperationKind.DeconstructionAssignment
    ];

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
    [
        Errors.UnexecutedStep,
        Errors.HiddenStepExecution,
        Errors.DiscardedSuccessfulValue,
        Errors.NonPrivateExecute,
        Errors.StepFromMapError,
        Errors.ErrorFromOrElse,
        Errors.ErrorSwitchWithoutCatchAll,
        Errors.StepsThatNeverRun,
        Errors.InvalidMaxDegreeOfParallelism,
        Errors.MissingOk,
        Errors.ReservedStepMember,
        Errors.SelfCallingMethod,
        Errors.WrongConditionAttribute,
        Errors.ProofWithoutAnswer,
        Errors.PrivateMethodUsage
    ];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(
            GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterCompilationStartAction(static start =>
        {
            var symbols = KnownTypeSymbols.GetOrCreate(start.Compilation);
            start.RegisterSyntaxNodeAction(
                context => HandlerRules.Analyze(context, symbols),
                SyntaxKind.InvocationExpression);
            if (!symbols.Result.IsEmpty)
            {
                Action<OperationAnalysisContext> checkResultUse = operation =>
                    CheckResultOutsideComposition(operation, symbols);
                start.RegisterOperationBlockStartAction(block =>
                {
                    // The authored composition check owns plan copies and operations in Execute.
                    if (block.IsGeneratedCode
                            && !block.OperationBlocks.IsEmpty
                            && GeneratedTree.IsFromFoam(
                                block.OperationBlocks[0].Syntax.SyntaxTree,
                                "Foam.PlanNodes.",
                                block.CancellationToken)
                        || block.OwningSymbol is IMethodSymbol method
                            && (
                                CompositionOperations.IsGeneratedResultConversion(method, symbols)
                                || IsStepExecute(method, symbols)
                                    && IsComposition(method, block.IsGeneratedCode, symbols)
                                || StepExecution.IsPrivateComposition(
                                    method,
                                    symbols,
                                    block.CancellationToken,
                                    includeRejected: true)))
                    {
                        return;
                    }

                    block.RegisterOperationAction(checkResultUse, s_resultUseKinds);
                });
            }
            if (symbols.StepMarker is { } marker)
            {
                start.RegisterOperationAction(
                    context => CheckPrivateUseOutsideComposition(context, symbols),
                    OperationKind.Invocation,
                    OperationKind.MethodReference);
                start.RegisterSyntaxNodeAction(
                    context => AnalyzeMethod(context, symbols, marker),
                    SyntaxKind.MethodDeclaration);
                start.RegisterSyntaxNodeAction(
                    context => HiddenErrorType.Analyze(context, symbols, marker),
                    SyntaxKind.RecordDeclaration,
                    SyntaxKind.RecordStructDeclaration);
                start.RegisterSyntaxNodeAction(
                    context => SelfCallingMethod.Analyze(context, symbols),
                    SyntaxKind.MethodDeclaration);
                start.RegisterSyntaxNodeAction(
                    context => MisplacedProof.Analyze(context, symbols),
                    SyntaxKind.Attribute);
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
            if (StepExecution.FindPrivateComposition(context, symbols, includeRejected: true) is { } composition)
            {
                CheckComposition(
                    context,
                    (MethodDeclarationSyntax)context.Node,
                    symbols,
                    marker,
                    composition.ContainingType);
            }
            return;
        }

        var syntax = (MethodDeclarationSyntax)context.Node;
        if (method.DeclaredAccessibility != Accessibility.Private)
        {
            var modifier = syntax.Modifiers.FirstOrDefault(static token =>
                token.Kind()
                    is SyntaxKind.PublicKeyword
                        or SyntaxKind.InternalKeyword
                        or SyntaxKind.ProtectedKeyword
                        or SyntaxKind.PrivateKeyword
            );
            var accessibility = method.DeclaredAccessibility switch
            {
                Accessibility.ProtectedOrInternal => "protected internal",
                Accessibility.ProtectedAndInternal => "private protected",
                var value => value.ToString().ToLowerInvariant()
            };
            context.ReportDiagnostic(
                Diagnostic.Create(
                    Errors.NonPrivateExecute,
                    (modifier.RawKind == 0 ? syntax.Identifier : modifier).GetLocation(),
                    method.ContainingType.Name,
                    accessibility));
        }

        if (StepExecution.IsComposition(context, method, symbols))
        {
            CheckComposition(context, syntax, symbols, marker, method.ContainingType);
        }
        else if (StepExecution.FindLeafContract(method, symbols) is { } contract)
        {
            CheckOutcomePayloads(context, BoundLeafOutcomes.Read(context, contract, symbols), symbols, isLeaf: true);
        }
    }

    private static void CheckOutcomePayloads(
        SyntaxNodeAnalysisContext context,
        IEnumerable<BoundLeafOutcomes.Outcome> outcomes,
        KnownTypeSymbols symbols,
        bool isLeaf = false,
        Action<Diagnostic, bool>? reportProjection = null)
    {
        foreach (var outcome in outcomes)
        {
            if (ReadOutcomePayload(outcome, isLeaf) is { } payload)
            {
                CheckProjection(
                    context,
                    payload,
                    outcome.Method!.Name,
                    symbols,
                    reportProjection: reportProjection,
                    model: outcome.Site.Model,
                    projectedType: ReadOkStepParameter(outcome, symbols),
                    inspectStoredValues: !isLeaf);
            }
        }
    }

    private static ExpressionSyntax? ReadOutcomePayload(BoundLeafOutcomes.Outcome outcome, bool isLeaf)
        => (
            outcome.Kind == BoundLeafOutcomes.OutcomeKind.Valid
            || !isLeaf && outcome.Kind == BoundLeafOutcomes.OutcomeKind.NonConcreteError)
        && outcome.Expression is InvocationExpressionSyntax { ArgumentList.Arguments: { Count: 1 } args }
            ? args[0].Expression
            : null;

    private static ITypeSymbol? ReadOkStepParameter(BoundLeafOutcomes.Outcome outcome, KnownTypeSymbols symbols)
        => CompositionOperations.IsOkOfStep(outcome.Method, symbols) ? outcome.Method!.Parameters[0].Type : null;

    private static void CheckComposition(
        SyntaxNodeAnalysisContext context,
        MethodDeclarationSyntax syntax,
        KnownTypeSymbols symbols,
        INamedTypeSymbol marker,
        INamedTypeSymbol owner)
    {
        if (!OperationBinding.CanReadMember(context.SemanticModel, syntax, context.CancellationToken))
        {
            return;
        }

        var factories = new CompositionFactoryCheck(
            context.SemanticModel,
            syntax,
            owner,
            symbols,
            context.CancellationToken);
        var guardedValues = new GuardedValueCheck(context, factories, marker, symbols);
        var hints = factories.BranchHints;
        BranchTypeCheck.Report(context, owner, hints);
        Action<Diagnostic, bool> reportProjection = (diagnostic, isTask) =>
        {
            if (!BranchTypeCheck.Covers(hints, diagnostic.Location.SourceSpan))
            {
                guardedValues.RecordProjection(diagnostic, isTask);
            }
        };
        if (syntax.Identifier.ValueText == "Execute")
        {
            CheckOutcomePayloads(
                context,
                CompositionErrorCheck.ReadResultOutcomes(
                    context.SemanticModel,
                    syntax,
                    owner,
                    symbols,
                    context.CancellationToken),
                symbols,
                reportProjection: (diagnostic, isTask) =>
                {
                    if (isTask
                        && syntax.SyntaxTree == diagnostic.Location.SourceTree
                        && syntax.Span.Contains(diagnostic.Location.SourceSpan))
                    {
                        reportProjection(diagnostic, isTask);
                    }
                    else
                    {
                        context.ReportDiagnostic(diagnostic);
                    }
                });
        }
        SyntaxNode? acceptedUse = null;
        var severalAcceptedUses = false;
        if (OperationBinding.Read(context.SemanticModel, syntax, context.CancellationToken) is { } body)
        {
            foreach (var operation in body.Descendants())
            {
                if (operation is IInvocationOperation or IMethodReferenceOperation
                    && operation.Syntax is ExpressionSyntax use
                    && !guardedValues.IsPlanPosition(use)
                    && !factories.HasReportedBindingError(use))
                {
                    if (ReadPrivatePlanMethod(operation, symbols, context.CancellationToken, owner) is { } target)
                    {
                        if (!guardedValues.IsPlanPositionWithCompilerErrors(use))
                        {
                            guardedValues.RecordPrivateUse(use, PrivateUseDiagnostic(use, target));
                        }
                    }
                    else if (operation is IInvocationOperation invocation
                        && use is InvocationExpressionSyntax call
                        && PrivateResultMethods.IsCandidate(invocation.TargetMethod, owner, symbols)
                        && !guardedValues.IsPlanPositionWithCompilerErrors(use)
                        && CompositionOperations.ReadResultProjection(
                            context.SemanticModel,
                            call,
                            invocation.TargetMethod,
                            owner,
                            symbols,
                            context.CancellationToken) != "let")
                    {
                        guardedValues.RecordResultUse(
                            use,
                            FoamDiagnosticBuilder
                                .Create(Errors.UnexecutedStep, use.GetLocation())
                                .Step(owner.TypeName())
                                .What(
                                    string.Format(
                                        StepUsageAnalyzer_PrivateResultUsedAsData,
                                        DiagnosticSource.Quote(use),
                                        owner))
                                .Guide(StepUsageAnalyzer_CheckProjection_ResultGuide)
                                .BuildDiagnostic());
                    }
                }
                if (ResultUse(operation, symbols) is not { } resultSite
                    || BranchTypeCheck.Covers(hints, resultSite.Span))
                {
                    continue;
                }

                if (operation is (IInvocationOperation or IConversionOperation { IsImplicit: true })
                    && guardedValues.IsPlanPosition(resultSite)
                    && !factories.HasCopiedResultUse(resultSite, copy => ResultUse(copy, symbols)))
                {
                    acceptedUse ??= resultSite;
                    severalAcceptedUses |= acceptedUse.Span != resultSite.Span;
                }
                else
                {
                    guardedValues.RecordResultUse(resultSite, ResultUseDiagnostic(resultSite, owner));
                }
            }
        }

        foreach (var node in syntax.DescendantNodes())
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            switch (node)
            {
                case SelectClauseSyntax select
                    when CompositionOperations.RunsSelectedStep(
                        context.SemanticModel,
                        select,
                        symbols,
                        context.CancellationToken):
                    break;
                case SelectClauseSyntax select:
                    CheckProjection(
                        context,
                        select.Expression,
                        "select",
                        symbols,
                        allowResultAdvice: true,
                        reportProjection);
                    break;
                case LetClauseSyntax let:
                    CheckProjection(context, let.Expression, "let", symbols, reportProjection: reportProjection);
                    break;
                case LocalDeclarationStatementSyntax local:
                    foreach (var variable in local.Declaration.Variables)
                    {
                        if (variable.Initializer is { } initializer
                            && SymbolExtensions.Unwrap(initializer.Value)
                                is not (
                                    IdentifierNameSyntax
                                    or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax }))
                        {
                            CheckProjection(
                                context,
                                initializer.Value,
                                "local",
                                symbols,
                                reportProjection: reportProjection);
                        }
                    }
                    break;
                case InvocationExpressionSyntax call:
                    if (!factories.HasMismatch(call) && guardedValues.GetMethod(call) is { } method)
                    {
                        guardedValues.Check(call, method);
                        CheckInvocation(
                            context,
                            call,
                            method,
                            marker,
                            symbols,
                            factories.PlanTree is not null,
                            reportProjection);
                    }
                    break;
                case ExpressionSyntax expression:
                    guardedValues.Check(expression);
                    break;
            }
        }
        // Only an accepted authored use can leave an unmapped copy that has not already been reported.
        if (!guardedValues.ReportProjections()
            && acceptedUse is not null
            && factories.HasUnmappedResultUse(copy => ResultUse(copy, symbols)))
        {
            var site = severalAcceptedUses
                ? (SyntaxNode?)syntax.ExpressionBody?.Expression ?? syntax.Body ?? (SyntaxNode)syntax
                : acceptedUse;
            context.ReportDiagnostic(ResultUseDiagnostic(site, owner));
        }
    }

    private static void CheckPrivateUseOutsideComposition(OperationAnalysisContext context, KnownTypeSymbols symbols)
    {
        if (context.IsGeneratedCode
                && GeneratedTree.IsFromFoam(context.Operation.Syntax.SyntaxTree, "Foam.", context.CancellationToken)
            || ReadPrivatePlanMethod(context.Operation, symbols, context.CancellationToken) is not { } target)
        {
            return;
        }

        var site = context.Operation.Syntax;
        if (site.FirstAncestorOrSelf<MethodDeclarationSyntax>() is { } declaration
            && context.Operation.SemanticModel?.GetDeclaredSymbol(declaration, context.CancellationToken)
                is IMethodSymbol method
            && (
                IsStepExecute(method, symbols) && IsComposition(method, context.IsGeneratedCode, symbols)
                || StepExecution.IsPrivateComposition(
                    method,
                    symbols,
                    context.CancellationToken,
                    includeRejected: true)))
        {
            // The composition walk can prefer a more specific error for this use.
            return;
        }

        context.ReportDiagnostic(PrivateUseDiagnostic(site, target));
    }

    private static IMethodSymbol? ReadPrivatePlanMethod(
        IOperation operation,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken,
        INamedTypeSymbol? owner = null)
    {
        var method = operation switch
        {
            IInvocationOperation call => call.TargetMethod,
            IMethodReferenceOperation reference => reference.Method,
            _ => null
        };
        if (method is null
            || !(
                owner is not null && PrivateMethodDiagnostics.IsPrivateStepMethod(method, owner, symbols)
                || StepExecution.IsPrivateComposition(
                    method.OriginalDefinition,
                    symbols,
                    cancellationToken,
                    includeRejected: true)))
        {
            return null;
        }
        for (var parent = operation.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is INameOfOperation)
            {
                return null;
            }
        }
        return method;
    }

    private static Diagnostic PrivateUseDiagnostic(SyntaxNode site, IMethodSymbol method)
        => FoamDiagnosticBuilder
            .Create(Errors.PrivateMethodUsage, site.GetLocation())
            .Step(method.ContainingType.TypeName())
            .What(string.Format(Errors_PrivateMethodOutsidePlan_What, method.ContainingType, method.Name))
            .BuildDiagnostic();

    private static bool IsStepExecute(IMethodSymbol method, KnownTypeSymbols symbols)
        => method is { Name: "Execute", MethodKind: MethodKind.Ordinary, ContainingType.IsRecord: true }
        && symbols.StepMarker is { } marker
        && method
            .ContainingType.GetAttributes()
            .Any(attribute => SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, marker));

    private static bool IsComposition(IMethodSymbol method, bool generated, KnownTypeSymbols symbols)
        => method.ReturnType.IsDefinition(symbols.Step)
        && (!generated || method.ContainingType.HasAttribute(symbols.StepContractAttribute));

    private static void CheckResultOutsideComposition(OperationAnalysisContext context, KnownTypeSymbols symbols)
    {
        if (ResultUse(context.Operation, symbols) is not { } site)
        {
            return;
        }

        for (var owner = context.ContainingSymbol; owner is IMethodSymbol method; owner = method.ContainingSymbol)
        {
            var isExecute = IsStepExecute(method, symbols);
            var execute = isExecute ? method : FindExecuteForHelper(method, symbols);
            if (execute is null)
            {
                continue;
            }

            if (isExecute && IsComposition(execute, context.IsGeneratedCode, symbols)
                || IsCheckedOutcomeUse(context, execute, symbols))
            {
                return;
            }
            break;
        }

        string? advice = null;
        if (context.Operation
                is IConversionOperation { OperatorMethod: { } resultOperator, SemanticModel: { } semanticModel }
            && CompositionOperations.IsGeneratedResultConversion(resultOperator, symbols)
            && site is ExpressionSyntax expression
            && FindBranch(expression) is { } branch
            && resultOperator.ReturnType.AllInterfaces.FirstOrDefault(type => type.IsDefinition(symbols.Step))
                is { } step)
        {
            advice = BranchResultAdvice(semanticModel, expression, branch, step, context.CancellationToken);
        }
        context.ReportDiagnostic(ResultUseDiagnostic(site, context.ContainingSymbol.ContainingType, advice));
    }

    private static IMethodSymbol? FindExecuteForHelper(IMethodSymbol method, KnownTypeSymbols symbols)
        => method.ContainingType is { } owner && LeafOutcomes.IsPrivateResultMethod(method, owner, symbols)
            ? owner.GetMembers("Execute").OfType<IMethodSymbol>().FirstOrDefault(item => IsStepExecute(item, symbols))
            : null;

    private static bool IsCheckedOutcomeUse(
        OperationAnalysisContext context,
        IMethodSymbol execute,
        KnownTypeSymbols symbols)
    {
        if (context.Operation is not (IConversionOperation or ICoalesceOperation or IInvocationOperation)
            || context.Operation.SemanticModel is not { } model
            || (execute.PartialImplementationPart ?? execute)
                .DeclaringSyntaxReferences.FirstOrDefault()
                ?.GetSyntax(context.CancellationToken)
                is not MethodDeclarationSyntax declaration)
        {
            return false;
        }

        var site = context.Operation.Syntax;
        var contract = StepExecution.FindLeafContract(execute, symbols);
        var owner = execute.ContainingType;
        var outcomes = contract is not null
            ? BoundLeafOutcomes.Read(model, declaration, contract, symbols, context.CancellationToken)
            : CompositionErrorCheck.ReadResultOutcomes(model, declaration, owner, symbols, context.CancellationToken);
        return outcomes.Any(ReportsOutcomeUse);

        bool IsAtSite(BoundLeafOutcomes.Outcome outcome)
            => outcome.Expression.SyntaxTree == site.SyntaxTree && outcome.Expression.Span == site.Span;

        bool ReportsOutcomeUse(BoundLeafOutcomes.Outcome outcome)
        {
            if (outcome.Kind == BoundLeafOutcomes.OutcomeKind.Unclear)
            {
                return (contract is null || context.Operation is not IInvocationOperation) && IsAtSite(outcome);
            }

            if (ReadOutcomePayload(outcome, isLeaf: contract is not null) is not { } payload)
            {
                return false;
            }

            var runnable = ReadOkStepParameter(outcome, symbols);
            return runnable is not null && IsAtSite(outcome)
                || (contract is null || runnable is not null)
                    && IsCoveredByProjection(payload, outcome.Site.Model, runnable);
        }

        bool IsCoveredByProjection(ExpressionSyntax expression, SemanticModel projectionModel, ITypeSymbol? runnable)
        {
            if (expression.SyntaxTree != site.SyntaxTree
                || !expression.Span.Contains(site.Span))
            {
                return false;
            }

            var projection = UnwrapProjection(expression, out _);
            var type = projectionModel.GetTypeInfo(projection, context.CancellationToken);
            return runnable is not null
                || ReadProjectionType(projectionModel, projection, type, symbols, context.CancellationToken) is not null
                || ProjectionParts(projection).Any(part => IsCoveredByProjection(part, projectionModel, null));
        }
    }

    private static string BranchResultAdvice(
        SemanticModel semanticModel,
        ExpressionSyntax arm,
        ExpressionSyntax branch,
        INamedTypeSymbol step,
        CancellationToken cancellationToken)
    {
        var type = step.ToMinimalDisplayString(semanticModel, arm.SpanStart);
        var operand = arm is CastExpressionSyntax cast ? cast.Expression : arm;
        var expression = operand
            is InvocationExpressionSyntax
                or ObjectCreationExpressionSyntax
                or IdentifierNameSyntax
                or MemberAccessExpressionSyntax
                or ParenthesizedExpressionSyntax
            ? operand.ToString()
            : $"({operand})";
        // Changing a branch in a var initializer can also break later uses of the local.
        var tree = branch.SyntaxTree;
        var originalRoot = tree.GetRoot(cancellationToken);
        var scope =
            branch
                .Ancestors()
                .FirstOrDefault(static node => node is MemberDeclarationSyntax and not GlobalStatementSyntax)
            ?? originalRoot;
        var branchMark = new SyntaxAnnotation();
        var scopeMark = new SyntaxAnnotation();
        var replacement = SyntaxFactory.ParseExpression($"({type}){expression}").WithTriviaFrom(arm);
        var changedBranch = branch.ReplaceNode(arm, replacement).WithAdditionalAnnotations(branchMark);
        var changedScope = scope.ReplaceNode(branch, changedBranch).WithAdditionalAnnotations(scopeMark);
        var editedTree = tree.WithRootAndOptions(originalRoot.ReplaceNode(scope, changedScope), tree.Options);
#pragma warning disable RS1030 // The suggested edit is in a different compilation than the analyzer's model.
        var editedModel = semanticModel.Compilation.ReplaceSyntaxTree(tree, editedTree).GetSemanticModel(editedTree);
#pragma warning restore RS1030
        var root = editedTree.GetRoot(cancellationToken);
        var info = editedModel.GetTypeInfo(root.GetAnnotatedNodes(branchMark).Single(), cancellationToken);
        var stepType = KnownTypeSymbols.GetOrCreate(editedModel.Compilation).Step;
        var span = root.GetAnnotatedNodes(scopeMark).Single().Span;
        return
            (info.Type.IsDefinition(stepType) || info.ConvertedType.IsDefinition(stepType))
            && !editedModel
                .GetDiagnostics(span, cancellationToken)
                .Any(static d => d.Severity == DiagnosticSeverity.Error)
            ? string.Format(StepUsageAnalyzer_CheckResultUse_GuideCast, type, DiagnosticSource.Quote(expression))
            : StepUsageAnalyzer_CheckResultUse_GuideExecute;
    }

    private static ExpressionSyntax? FindBranch(ExpressionSyntax site)
    {
        while (
            site.Parent is ParenthesizedExpressionSyntax
            || site.Parent.IsKind(SyntaxKind.SuppressNullableWarningExpression)
        )
        {
            site = (ExpressionSyntax)site.Parent;
        }

        return site.Parent switch
        {
            ConditionalExpressionSyntax conditional when site != conditional.Condition => conditional,
            SwitchExpressionArmSyntax arm when site == arm.Expression => arm.Parent as SwitchExpressionSyntax,
            _ => null
        };
    }

    private static SyntaxNode? ResultUse(IOperation operation, KnownTypeSymbols symbols)
    {
        var isResultUse = operation switch
        {
            IInvocationOperation call => CompositionOperations.IsOkOfStep(call.TargetMethod, symbols),
            IMethodReferenceOperation method => CompositionOperations.IsOkOfStep(method.Method, symbols),
            IConversionOperation conversion => HasResultConversion(
                conversion.OperatorMethod,
                conversion.Operand.Type,
                conversion.Type,
                conversion.SemanticModel,
                symbols),
            ICoalesceOperation coalesce => HasResultConversion(
                coalesce.ValueConversion.MethodSymbol,
                coalesce.Value.Type,
                coalesce.Type,
                coalesce.SemanticModel,
                symbols),
            ICompoundAssignmentOperation compound => HasResultConversion(
                compound.InConversion.MethodSymbol,
                compound.Target.Type,
                compound.OperatorMethod?.Parameters.FirstOrDefault()?.Type,
                compound.SemanticModel,
                symbols)
                || HasResultConversion(
                    compound.OutConversion.MethodSymbol,
                    compound.OperatorMethod?.ReturnType,
                    compound.Target.Type,
                    compound.SemanticModel,
                    symbols),
            ISpreadOperation { Parent: ICollectionExpressionOperation collection, SemanticModel: { } model } spread =>
                HasResultConversion(
                    spread.ElementConversion.MethodSymbol,
                    spread.ElementType,
                    ForEachTypes.CollectionElementType(model.Compilation, collection)
                        ?? ForEachTypes.ElementType(model.Compilation, collection.Type),
                    model,
                    symbols),
            IForEachLoopOperation { Syntax: CommonForEachStatementSyntax loop, SemanticModel: { } model } each =>
                HasForEachResultConversion(each, loop, model, symbols),
            IDeconstructionAssignmentOperation
            {
                Syntax: AssignmentExpressionSyntax syntax,
                SemanticModel: { } model
            } assignment => HasDeconstructionResultConversion(
                model.GetDeconstructionInfo(syntax),
                assignment.Value.Type,
                assignment.Target.Type,
                model,
                symbols),
            _ => false
        };
        if (!isResultUse)
        {
            return null;
        }

        for (var current = operation.Parent; current is not null; current = current.Parent)
        {
            if (current.Kind == OperationKind.Invalid)
            {
                return null;
            }
        }
        return operation is ICoalesceOperation coalesceUse ? coalesceUse.Value.Syntax : operation.Syntax;
    }

    private static bool HasResultConversion(
        IMethodSymbol? conversion,
        ITypeSymbol? source,
        ITypeSymbol? target,
        SemanticModel? model,
        KnownTypeSymbols symbols)
        => CompositionOperations.IsGeneratedResultConversion(conversion, symbols)
        || model is not null && HasTupleResultConversion(source, target, model.Compilation, symbols);

    private static bool HasForEachResultConversion(
        IForEachLoopOperation each,
        CommonForEachStatementSyntax loop,
        SemanticModel model,
        KnownTypeSymbols symbols)
    {
        var info = model.GetForEachStatementInfo(loop);
        var target = each.LoopControlVariable is IVariableDeclaratorOperation variable
            ? variable.Symbol.Type
            : each.LoopControlVariable.Type;
        return HasResultConversion(
                info.CurrentConversion.MethodSymbol,
                info.CurrentProperty?.Type,
                info.ElementType,
                model,
                symbols)
            || HasResultConversion(info.ElementConversion.MethodSymbol, info.ElementType, target, model, symbols)
            || loop is ForEachVariableStatementSyntax deconstruction
                && HasDeconstructionResultConversion(
                    model.GetDeconstructionInfo(deconstruction),
                    info.ElementType,
                    target,
                    model,
                    symbols);
    }

    private static bool HasDeconstructionResultConversion(
        DeconstructionInfo info,
        ITypeSymbol? source,
        ITypeSymbol? target,
        SemanticModel model,
        KnownTypeSymbols symbols)
    {
        if (info.Nested.IsDefaultOrEmpty)
        {
            return HasResultConversion(info.Conversion?.MethodSymbol, source, target, model, symbols);
        }

        var outputs = info.Method?.Parameters.Where(static parameter => parameter.RefKind == RefKind.Out).ToArray();
        for (var i = 0; i < info.Nested.Length; i++)
        {
            var from = outputs is not null && i < outputs.Length ? outputs[i].Type : TupleElementType(source, i);
            if (HasDeconstructionResultConversion(info.Nested[i], from, TupleElementType(target, i), model, symbols))
            {
                return true;
            }
        }
        return false;
    }

    private static ITypeSymbol? TupleElementType(ITypeSymbol? type, int index)
        => UnwrapNullable(type) is INamedTypeSymbol { IsTupleType: true } tuple && index < tuple.TupleElements.Length
            ? tuple.TupleElements[index].Type
            : null;

    private static bool HasTupleResultConversion(
        ITypeSymbol? source,
        ITypeSymbol? target,
        Compilation compilation,
        KnownTypeSymbols symbols)
    {
        if (UnwrapNullable(source) is not INamedTypeSymbol { IsTupleType: true } from
            || UnwrapNullable(target) is not INamedTypeSymbol { IsTupleType: true } to
            || from.TupleElements.Length != to.TupleElements.Length)
        {
            return false;
        }

        for (var i = 0; i < from.TupleElements.Length; i++)
        {
            var field = from.TupleElements[i].Type;
            var result = to.TupleElements[i].Type;
            if (CompositionOperations.IsGeneratedResultConversion(
                    compilation.ClassifyConversion(field, result).MethodSymbol,
                    symbols) || HasTupleResultConversion(field, result, compilation, symbols))
            {
                return true;
            }
        }
        return false;
    }

    private static ITypeSymbol? UnwrapNullable(ITypeSymbol? type)
        => type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : type;

    private static Diagnostic ResultUseDiagnostic(SyntaxNode site, INamedTypeSymbol? owner, string? advice = null)
        => FoamDiagnosticBuilder
            .Create(Errors.UnexecutedStep, site.GetLocation())
            .Step(owner?.TypeName() ?? "")
            .What(string.Format(StepUsageAnalyzer_CheckProjection_What, DiagnosticSource.Quote(site), owner))
            .Guide(advice ?? StepUsageAnalyzer_CheckResultUse_Fix)
            .BuildDiagnostic();

    private static void CheckInvocation(
        SyntaxNodeAnalysisContext context,
        InvocationExpressionSyntax call,
        IMethodSymbol method,
        INamedTypeSymbol marker,
        KnownTypeSymbols symbols,
        bool hasPlan,
        Action<Diagnostic, bool> reportProjection)
    {
        var name = method.Name;
        if (name == "Select")
        {
            CheckSelect(context, call, method, symbols);
        }
        if (CompositionOperations.IsHiddenExecution(context, call, method, marker, symbols))
        {
            var step = ((IMethodSymbol)context.ContainingSymbol!).ContainingType;
            var diagnostic = FoamDiagnosticBuilder
                .Create(Errors.HiddenStepExecution, call.Expression.GetLocation())
                .Step(step.TypeName())
                .What(string.Format(StepUsageAnalyzer_CheckInvocation_What, step, DiagnosticSource.Quote(call)))
                .Found(string.Format(StepUsageAnalyzer_CheckInvocation_Found, method.ToDisplayString()));
            if (call.Parent is ArrowExpressionClauseSyntax or ReturnStatementSyntax
                && name == "RunAsync"
                && call.Expression is MemberAccessExpressionSyntax { Expression: InvocationExpressionSyntax receiver }
                && context.SemanticModel.GetSymbolInfo(receiver, context.CancellationToken).Symbol
                    is IMethodSymbol factory
                && CompositionFactoryCheck.IsFactory(factory, context.Compilation, symbols))
            {
                diagnostic.FixWithMessage(
                    receiver.ToString(),
                    string.Format(StepUsageAnalyzer_CheckInvocation_Fix, DiagnosticSource.Quote(receiver)));
            }
            else
            {
                diagnostic.Guide(StepUsageAnalyzer_CheckInvocation_Guide);
            }
            context.ReportDiagnostic(diagnostic.Avoid(StepUsageAnalyzer_CheckInvocation_Avoid).BuildDiagnostic());
            return;
        }

        if (CompositionOperations.IsFactory(method, symbols) || !CompositionOperations.IsFramework(method, marker))
        {
            return;
        }

        var args = call.ArgumentList.Arguments;
        if (name == "ParallelForEach" && method.ContainingType.IsDefinition(symbols.Flow))
        {
            CheckMaxDegreeOfParallelism(context, call);
        }
        if (name == "Do"
            && args.Count == 1
            && call.Expression is MemberAccessExpressionSyntax member)
        {
            CheckDiscard(context, call, member.Expression, args[0].Expression, symbols);
        }
        if (CompositionOperationTable.Has(name, CompositionOperationFlags.LeafOutcome)
            && !CompositionOperations.IsOkOfStep(method, symbols)
            && args.Count == 1)
        {
            CheckProjection(context, args[0].Expression, name, symbols, reportProjection: reportProjection);
        }
        if (name == "Map" && args.Count == 1)
        {
            var selector = SymbolExtensions.Unwrap(args[0].Expression);
            switch (selector)
            {
                case LambdaExpressionSyntax { Body: ExpressionSyntax projection }:
                    CheckProjection(context, projection, name, symbols, allowResultAdvice: true, reportProjection);
                    break;
                case LambdaExpressionSyntax { Body: BlockSyntax block }:
                    CheckMapBlock(context, block, symbols, reportProjection);
                    break;
                case SimpleNameSyntax
                or MemberAccessExpressionSyntax
                    when hasPlan
                        && method.ContainingType.IsDefinition(symbols.StepExtensions)
                        && context.SemanticModel.GetSymbolInfo(selector, context.CancellationToken).Symbol
                            is IMethodSymbol { ReturnType: var returned }:
                    // The converted delegate type can widen the return to object.
                    CheckProjection(
                        context,
                        selector,
                        name,
                        symbols,
                        reportProjection: reportProjection,
                        projectedType: returned);
                    break;
            }
        }
        if (name == "Provide" && args.Count is 2 or 3)
        {
            CheckProjection(
                context,
                SymbolExtensions.ArgumentFor(args, 1, "resource"),
                name,
                symbols,
                reportProjection: reportProjection);
        }
    }

    private static void CheckMaxDegreeOfParallelism(SyntaxNodeAnalysisContext context, InvocationExpressionSyntax call)
    {
        // An omitted argument has the constant value -1.
        if (OperationBinding.Read(context.SemanticModel, call, context.CancellationToken)
                is not IInvocationOperation invocation
            || invocation.Arguments.FirstOrDefault(static argument =>
                argument.Parameter?.Name == "maxDegreeOfParallelism"
            )
                is not { Value: { ConstantValue: { HasValue: true, Value: int limit } } value }
            || limit is -1 or > 0)
        {
            return;
        }

        var source = DiagnosticSource.Quote(SymbolExtensions.ArgumentFor(call.ArgumentList.Arguments, 0, "source"));
        var step = CompositionName(context);
        context.ReportDiagnostic(
            FoamDiagnosticBuilder
                .Create(Errors.InvalidMaxDegreeOfParallelism, value.Syntax.GetLocation())
                .What(string.Format(StepUsageAnalyzer_CheckMaxDegreeOfParallelism_What, source, step, limit))
                .Found(StepUsageAnalyzer_CheckMaxDegreeOfParallelism_Found)
                .Guide(StepUsageAnalyzer_CheckMaxDegreeOfParallelism_Guide)
                .Step(step)
                .BuildDiagnostic());
    }

    private static void CheckSelect(
        SyntaxNodeAnalysisContext context,
        InvocationExpressionSyntax call,
        IMethodSymbol method,
        KnownTypeSymbols symbols)
    {
        if (method.TypeArguments.Length != 2
            || !CompositionOperations.IsComputation(method.TypeArguments[1], symbols)
            || !(
                SymbolEqualityComparer.Default.Equals(
                    method.ContainingType,
                    context.Compilation.GetTypeByMetadataName("System.Linq.Enumerable"))
                || SymbolEqualityComparer.Default.Equals(
                    method.ContainingType,
                    context.Compilation.GetTypeByMetadataName("System.Linq.ImmutableArrayExtensions"))))
        {
            return;
        }

        var args = call.ArgumentList.Arguments;
        var source = method.ReducedFrom is null
            ? SymbolExtensions.ArgumentFor(args, 0, "source")
            : call.Expression switch
            {
                MemberAccessExpressionSyntax member => member.Expression,
                MemberBindingExpressionSyntax => call.Ancestors()
                    .OfType<ConditionalAccessExpressionSyntax>()
                    .FirstOrDefault()
                    ?.Expression,
                _ => null
            };
        var step = ((IMethodSymbol)context.ContainingSymbol!).ContainingType;
        var diagnostic = FoamDiagnosticBuilder
            .Create(Errors.StepsThatNeverRun, call.GetLocation())
            .Step(step.TypeName())
            .What(string.Format(StepUsageAnalyzer_CheckSelect_What, DiagnosticSource.Quote(call), step))
            .Found(StepUsageAnalyzer_CheckSelect_Found);
        // Task.WhenAll takes a sequence, so an author who writes this wants the steps to overlap.
        var overlaps =
            call.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax outerCall }
            && SymbolExtensions.NameOf(outerCall.Expression) == "WhenAll";
        var guide = source is null
            ? (overlaps ? StepUsageAnalyzer_CheckSelect_GuideParallel : StepUsageAnalyzer_CheckSelect_GuideForEach)
            : string.Format(
                overlaps
                    ? StepUsageAnalyzer_CheckSelect_GuideParallelSource
                    : StepUsageAnalyzer_CheckSelect_GuideForEachSource,
                DiagnosticSource.Quote(source));
        if (source is not null
            && call.Expression is MemberAccessExpressionSyntax
            && method.ReducedFrom is not null
            && method.Parameters[0].Type is INamedTypeSymbol { DelegateInvokeMethod.Parameters.Length: 1 }
            && args.Count == 1
            && args[0] is { NameColon: null, Expression: LambdaExpressionSyntax { Body: ExpressionSyntax } lambda }
            && FindSelectTarget(context, call, symbols) is { } target)
        {
            var each = $"global::Foam.Flow.ForEach({source}, {lambda})";
            diagnostic.FixWithMessage(
                target.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Map" } map
                && call.Parent is LambdaExpressionSyntax outer
                    ? $"{map.Expression}.Then({outer.ReplaceNode(call, SyntaxFactory.ParseExpression(each))})"
                    : each,
                guide);
        }
        else
        {
            diagnostic.Guide(guide);
        }

        context.ReportDiagnostic(diagnostic.BuildDiagnostic());
    }

    private static InvocationExpressionSyntax? FindSelectTarget(
        SyntaxNodeAnalysisContext context,
        InvocationExpressionSyntax call,
        KnownTypeSymbols symbols)
    {
        var argument = (call.Parent is LambdaExpressionSyntax lambda ? lambda.Parent : call.Parent) as ArgumentSyntax;
        if (argument?.Parent is not ArgumentListSyntax { Arguments.Count: 1, Parent: InvocationExpressionSyntax target }
            || context.SemanticModel.GetSymbolInfo(target, context.CancellationToken).Symbol is not IMethodSymbol method
            || !(
                call.Parent == argument && method.Name == "Ok" && method.ContainingType.IsDefinition(symbols.Flow)
                || call.Parent is LambdaExpressionSyntax
                    && method.Name == "Map"
                    && target.Expression is MemberAccessExpressionSyntax { Name: IdentifierNameSyntax }
                    && method.ContainingType.IsDefinition(symbols.StepExtensions)))
        {
            return null;
        }

        ExpressionSyntax current = target;
        while (true)
        {
            switch (current.Parent)
            {
                case ArrowExpressionClauseSyntax { Parent: MethodDeclarationSyntax methodDeclaration }
                    when methodDeclaration == context.Node:
                case ReturnStatementSyntax { Parent.Parent: MethodDeclarationSyntax declaration }
                    when declaration == context.Node:
                    return target;
                case ParenthesizedExpressionSyntax parens:
                    current = parens;
                    break;
                case MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax outer } member
                    when member.Expression == current
                        && context.SemanticModel.GetSymbolInfo(outer, context.CancellationToken).Symbol
                            is IMethodSymbol operation
                        && operation.ContainingType.IsDefinition(symbols.StepExtensions):
                    current = outer;
                    break;
                case LambdaExpressionSyntax
                {
                    Parent: ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax continuation }
                }
                    when context.SemanticModel.GetSymbolInfo(continuation, context.CancellationToken).Symbol
                        is IMethodSymbol bind
                        && CompositionOperationTable.Has(bind.Name, CompositionOperationFlags.Continuation)
                        && bind.ContainingType.IsDefinition(symbols.StepExtensions):
                    current = continuation;
                    break;
                default:
                    return null;
            }
        }
    }

    private static void CheckMapBlock(
        SyntaxNodeAnalysisContext context,
        BlockSyntax block,
        KnownTypeSymbols symbols,
        Action<Diagnostic, bool> reportProjection)
    {
        foreach (var node in block.DescendantNodes())
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (node is ReturnStatementSyntax { Expression: { } returned }
                && node.Ancestors()
                    .FirstOrDefault(static ancestor =>
                        ancestor is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax
                    ) == block.Parent)
            {
                var expression = UnwrapProjection(returned, out _);
                var model = context.SemanticModel;
                var type = model.GetTypeInfo(expression, context.CancellationToken);
                CheckTaskProjection(
                    context,
                    model,
                    expression,
                    "Map",
                    type.Type ?? type.ConvertedType,
                    symbols,
                    reportProjection);
            }

            switch (node)
            {
                case ExpressionSyntax expression
                    when expression is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax:
                    // The composition walk already checks local initializers.
                    if (expression.Parent
                        is not EqualsValueClauseSyntax { Parent.Parent.Parent: LocalDeclarationStatementSyntax })
                    {
                        CheckProjection(
                            context,
                            expression,
                            "Map",
                            symbols,
                            reportProjection: reportProjection,
                            checkTask: false);
                    }
                    break;
                case ReturnStatementSyntax
                {
                    Expression: IdentifierNameSyntax or MemberAccessExpressionSyntax
                } statement:
                    CheckProjection(
                        context,
                        statement.Expression,
                        "Map",
                        symbols,
                        reportProjection: reportProjection,
                        checkTask: false);
                    break;
            }
        }
    }

    // The exact value type, especially for a target-typed lambda, is only
    // available once the compiler has bound the generated factories.
    private static void CheckDiscard(
        SyntaxNodeAnalysisContext context,
        ExpressionSyntax expression,
        ExpressionSyntax source,
        ExpressionSyntax operand,
        KnownTypeSymbols symbols)
    {
        var info = context.SemanticModel.GetTypeInfo(operand, context.CancellationToken);
        var type = info.ConvertedType ?? info.Type;
        if (type is INamedTypeSymbol { DelegateInvokeMethod: { } invoke })
        {
            type = invoke.ReturnType;
        }
        var step = type.IsDefinition(symbols.Step)
            ? (INamedTypeSymbol)type!
            : type?.AllInterfaces.FirstOrDefault(i => i.IsDefinition(symbols.Step));
        if (step?.TypeArguments[0] is { TypeKind: not TypeKind.Error } value
            && !value.IsDefinition(symbols.Unit))
        {
            var location = operand.GetLocation();
            var stepName = CompositionName(context);
            var valueType = value.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            var diagnostic = FoamDiagnosticBuilder.Create(Errors.DiscardedSuccessfulValue, location).Step(stepName);
            var result =
                context.SemanticModel.GetTypeInfo(expression, context.CancellationToken).Type as INamedTypeSymbol;
            if (result?.IsDefinition(symbols.Step) == true
                && SymbolEqualityComparer.IncludeNullability.Equals(result.TypeArguments[0], value)
                && FixSuggestion.ReadCode(source) is { } primary
                && FixSuggestion.ReadCode(operand) is { } continuation)
            {
                diagnostic.FixChoicesWithMessage(
                    [new FixSuggestion.KeepContinuation(primary, continuation)],
                    CompositionStyle.Fluent,
                    StepUsageAnalyzer_CheckDiscard_Fix);
            }
            Report(
                context,
                Errors.DiscardedSuccessfulValue,
                location,
                diagnostic.BuildWithOptionalFixArgument(
                    expression.ToString(),
                    stepName,
                    operand.ToString(),
                    valueType));
        }
    }

    private static string CompositionName(SyntaxNodeAnalysisContext context)
        => context
            .SemanticModel.GetDeclaredSymbol((MethodDeclarationSyntax)context.Node, context.CancellationToken)!
            .ContainingType.ToDisplayString();

    private static void Report(
        SyntaxNodeAnalysisContext context,
        DiagnosticDescriptor descriptor,
        Location location,
        DiagnosticInfo diagnostic)
        => context.ReportDiagnostic(
            Diagnostic.Create(
                descriptor,
                location,
                diagnostic.Properties.ToRoslyn(descriptor.Id),
                diagnostic.Arguments.ToArray()));

    private static void CheckProjection(
        SyntaxNodeAnalysisContext context,
        ExpressionSyntax expression,
        string kind,
        KnownTypeSymbols symbols,
        bool allowResultAdvice = false,
        Action<Diagnostic, bool>? reportProjection = null,
        SemanticModel? model = null,
        ITypeSymbol? projectedType = null,
        bool inspectStoredValues = false,
        bool checkTask = true)
    {
        var projectionModel = model ?? context.SemanticModel;
        expression = UnwrapProjection(expression, out var suppressed);
        allowResultAdvice &= !suppressed;

        var owner = ((IMethodSymbol)context.ContainingSymbol!).ContainingType;
        var resultProjection =
            kind is "let" or "Map"
            && expression is InvocationExpressionSyntax call
            && projectionModel.GetSymbolInfo(call, context.CancellationToken).Symbol is IMethodSymbol method
                ? CompositionOperations.ReadResultProjection(
                    projectionModel,
                    call,
                    method,
                    owner,
                    symbols,
                    context.CancellationToken)
                : null;
        if (resultProjection == "let")
        {
            // The binding analyzer reports this as an indirect step value.
            return;
        }

        var typeInfo = projectionModel.GetTypeInfo(expression, context.CancellationToken);
        var stepType =
            ReadProjectionType(projectionModel, expression, typeInfo, symbols, context.CancellationToken)
            ?? (
                kind != "Map"
                || CompositionOperations.IsComputation(projectedType, symbols)
                || projectedType.IsDefinition(symbols.Failure)
                    ? projectedType
                    : null);
        if (stepType is not null)
        {
            if (model is not null
                && typeInfo.Type is INamedTypeSymbol concrete
                && StepRequirement.HasContract(concrete, context.Compilation, symbols)
                && StepRequirement.Read(concrete, context.Compilation, symbols, context.CancellationToken)
                    is { } requirements)
            {
                Report(GuardedValueCheck.CreateDiagnostic(expression, owner, requirements, stored: false));
                return;
            }
            var diagnostic = FoamDiagnosticBuilder
                .Create(Errors.UnexecutedStep, expression.GetLocation())
                .Step(owner.TypeName())
                .What(string.Format(StepUsageAnalyzer_CheckProjection_What, DiagnosticSource.Quote(expression), owner))
                .Found(string.Format(StepUsageAnalyzer_CheckProjection_Found, kind, stepType));
            if (resultProjection == "Map"
                || (kind is "Map" or "let" && HasPrivateResultArm(expression)))
            {
                diagnostic.Guide(StepUsageAnalyzer_CheckProjection_ResultGuide);
            }
            else
            {
                AddProjectionFix(
                    diagnostic,
                    context,
                    projectionModel,
                    expression,
                    kind,
                    symbols,
                    allowResultAdvice && typeInfo.Type.IsDefinition(symbols.Result));
            }
            Report(diagnostic.BuildDiagnostic());
            return;
        }

        if (checkTask
            && kind is "Map" or "let" or "select" or "Ok" or "Provide"
            && CheckTaskProjection(
                context,
                projectionModel,
                expression,
                kind,
                projectedType ?? typeInfo.Type ?? typeInfo.ConvertedType,
                symbols,
                reportProjection))
        {
            return;
        }

        // A projection widened to object can hide an unexecuted step in one arm.
        foreach (var part in ProjectionParts(expression))
        {
            CheckProjection(
                context,
                part,
                kind,
                symbols,
                reportProjection: reportProjection,
                model: projectionModel,
                inspectStoredValues: inspectStoredValues,
                checkTask: checkTask);
        }

        if (inspectStoredValues)
        {
            foreach (var part in StoredValueParts(expression))
            {
                CheckStoredValue(part);
            }
        }

        void Report(Diagnostic diagnostic)
        {
            if (reportProjection is null)
            {
                context.ReportDiagnostic(diagnostic);
            }
            else
            {
                reportProjection(diagnostic, false);
            }
        }

        bool HasPrivateResultArm(ExpressionSyntax arm)
            => arm is InvocationExpressionSyntax call
                && projectionModel.GetSymbolInfo(call, context.CancellationToken).Symbol is IMethodSymbol helper
                && PrivateResultMethods.IsCandidate(helper, owner, symbols)
            || ProjectionParts(arm).Any(HasPrivateResultArm);

        void CheckStoredValue(ExpressionSyntax part)
        {
            var type = projectionModel.GetTypeInfo(part, context.CancellationToken).Type;
            if (type is INamedTypeSymbol step
                && StepRequirement.HasContract(step, context.Compilation, symbols)
                && StepRequirement.Read(step, context.Compilation, symbols, context.CancellationToken)
                    is { } requirements)
            {
                context.ReportDiagnostic(GuardedValueCheck.CreateDiagnostic(part, owner, requirements, stored: false));
                return;
            }

            foreach (var child in ProjectionParts(part).Concat(StoredValueParts(part)))
            {
                CheckStoredValue(child);
            }
        }
    }

    private static bool CheckTaskProjection(
        SyntaxNodeAnalysisContext context,
        SemanticModel model,
        ExpressionSyntax expression,
        string kind,
        ITypeSymbol? type,
        KnownTypeSymbols symbols,
        Action<Diagnostic, bool>? reportProjection)
    {
        if (type is not INamedTypeSymbol { TypeArguments.Length: 1 } task)
        {
            return false;
        }

        var definition = task.MetadataName switch
        {
            "Task`1" => symbols.Task?.ContainingAssembly.GetTypeByMetadataName(WellKnownTypes.Task + "`1"),
            "ValueTask`1" => symbols.ValueTask?.ContainingAssembly.GetTypeByMetadataName(
                WellKnownTypes.ValueTask + "`1"),
            _ => null
        };
        if (!SymbolEqualityComparer.Default.Equals(task.OriginalDefinition, definition))
        {
            return false;
        }

        var payload = GetNullableUnderlyingType(task.TypeArguments[0]) ?? task.TypeArguments[0];
        if (!CompositionOperations.IsComputation(payload, symbols)
            && !(payload is INamedTypeSymbol named && StepRequirement.HasContract(named, context.Compilation, symbols)))
        {
            return false;
        }

        if (GuardedStepUse.HasGuardedConversion(model, expression, symbols, context.CancellationToken))
        {
            return true;
        }

        var owner = ((IMethodSymbol)context.ContainingSymbol!).ContainingType;
        var diagnostic = FoamDiagnosticBuilder
            .Create(Errors.UnexecutedStep, expression.GetLocation())
            .Step(owner.TypeName())
            .What(string.Format(StepUsageAnalyzer_CheckProjection_What, DiagnosticSource.Quote(expression), owner))
            .Found(
                string.Format(
                    StepUsageAnalyzer_CheckProjection_Found,
                    kind,
                    task.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)))
            .Guide(StepUsageAnalyzer_CheckTaskProjection_Guide)
            .BuildDiagnostic();
        if (reportProjection is null)
        {
            context.ReportDiagnostic(diagnostic);
        }
        else
        {
            reportProjection(diagnostic, true);
        }
        return true;
    }

    private static ExpressionSyntax UnwrapProjection(ExpressionSyntax expression, out bool suppressed)
    {
        expression = SymbolExtensions.Unwrap(expression);
        suppressed = false;
        while (
            expression is PostfixUnaryExpressionSyntax suppression
            && suppression.IsKind(SyntaxKind.SuppressNullableWarningExpression)
        )
        {
            expression = SymbolExtensions.Unwrap(suppression.Operand);
            suppressed = true;
        }
        return expression;
    }

    private static ITypeSymbol? ReadProjectionType(
        SemanticModel model,
        ExpressionSyntax expression,
        TypeInfo info,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
        => CompositionOperations.IsComputation(info.Type, symbols) || info.Type.IsDefinition(symbols.Failure)
            ? info.Type
            : FindComputationConversion(model, expression, info, symbols, cancellationToken);

    private static IEnumerable<ExpressionSyntax> StoredValueParts(ExpressionSyntax expression)
        => expression switch
        {
            TupleExpressionSyntax tuple => tuple.Arguments.Select(static arg => arg.Expression),
            CollectionExpressionSyntax collection => collection
                .Elements.Select(static element =>
                    element switch
                    {
                        ExpressionElementSyntax item => item.Expression,
                        SpreadElementSyntax spread => spread.Expression,
                        _ => null
                    }
                )
                .OfType<ExpressionSyntax>(),
            AnonymousObjectCreationExpressionSyntax anonymous => anonymous.Initializers.Select(static item =>
                item.Expression
            ),
            BaseObjectCreationExpressionSyntax created => (created.ArgumentList?.Arguments ?? default)
                .Select(static arg => arg.Expression)
                .Concat(created.Initializer is { } initializer ? StoredValueParts(initializer) : []),
            ArrayCreationExpressionSyntax { Initializer: { } init } => init.Expressions,
            ImplicitArrayCreationExpressionSyntax array => array.Initializer.Expressions,
            InitializerExpressionSyntax init => init.Expressions.Select(static item =>
                item is AssignmentExpressionSyntax assignment ? assignment.Right : item
            ),
            _ => []
        };

    private static IEnumerable<ExpressionSyntax> ProjectionParts(ExpressionSyntax expression)
        => expression switch
        {
            ParenthesizedExpressionSyntax group => [group.Expression],
            PostfixUnaryExpressionSyntax suppression
                when suppression.IsKind(SyntaxKind.SuppressNullableWarningExpression) => [suppression.Operand],
            CastExpressionSyntax cast => [cast.Expression],
            BinaryExpressionSyntax conversion when conversion.IsKind(SyntaxKind.AsExpression) => [conversion.Left],
            BinaryExpressionSyntax coalesce when coalesce.IsKind(SyntaxKind.CoalesceExpression) =>
            [
                coalesce.Left,
                coalesce.Right
            ],
            ConditionalExpressionSyntax conditional => [conditional.WhenTrue, conditional.WhenFalse],
            SwitchExpressionSyntax match => match.Arms.Select(static arm => arm.Expression),
            _ => []
        };

    private static ITypeSymbol? FindComputationConversion(
        SemanticModel model,
        ExpressionSyntax expression,
        TypeInfo typeInfo,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        var contextualConversion = SymbolEqualityComparer.Default.Equals(typeInfo.Type, typeInfo.ConvertedType)
            ? default
            : model.GetConversion(expression, cancellationToken);
        var contextualOperator = contextualConversion.IsUserDefined ? contextualConversion.MethodSymbol : null;
        if (contextualOperator is null && expression is not CastExpressionSyntax)
        {
            return null;
        }

        var operation = OperationBinding.Read(model, expression, cancellationToken);
        if (contextualOperator is not null
            && (
                ReturnsComputation(contextualOperator, symbols)
                || CompositionOperations.IsComputation(typeInfo.ConvertedType, symbols)))
        {
            // The contextual operator can be followed by a standard widening conversion.
            for (var parent = operation?.Parent; parent is IConversionOperation conversion; parent = conversion.Parent)
            {
                if (SymbolEqualityComparer.Default.Equals(conversion.OperatorMethod, contextualOperator))
                {
                    if (!IsLiftedFromEmptyNullable(conversion, contextualOperator))
                    {
                        return ReturnsComputation(contextualOperator, symbols)
                            ? contextualOperator.ReturnType
                            : typeInfo.ConvertedType;
                    }

                    break;
                }
            }
        }

        if (expression is CastExpressionSyntax)
        {
            while (operation is IConversionOperation conversion)
            {
                if (conversion.OperatorMethod is { } method
                    && ReturnsComputation(method, symbols)
                    && !IsLiftedFromEmptyNullable(conversion, method))
                {
                    return method.ReturnType;
                }

                operation = conversion.Operand;
            }
        }

        return null;
    }

    private static void AddProjectionFix(
        FoamDiagnosticBuilder diagnostic,
        SyntaxNodeAnalysisContext context,
        SemanticModel model,
        ExpressionSyntax expression,
        string kind,
        KnownTypeSymbols symbols,
        bool canContinueWithResult)
    {
        if (canContinueWithResult && IsInlineResult(model, expression, symbols, context.CancellationToken))
        {
            diagnostic.Guide(
                kind == "Map"
                    ? StepUsageAnalyzer_AddProjectionFix_Guide
                    : StepUsageAnalyzer_AddProjectionFix_GuideQueryProjection);
            return;
        }

        diagnostic.Guide(StepUsageAnalyzer_AddProjectionFix_GuideReturnedStep);
        if (expression is not InvocationExpressionSyntax projected
            || model.GetSymbolInfo(projected, context.CancellationToken).Symbol is not IMethodSymbol factory
            || !CompositionFactoryCheck.IsFactory(factory, context.Compilation, symbols))
        {
            return;
        }

        if (kind == "Ok"
            && ((IMethodSymbol)context.ContainingSymbol!).ReturnType.IsDefinition(symbols.Step)
            && expression.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax ok }
            && ok.Parent is ArrowExpressionClauseSyntax or ReturnStatementSyntax or LambdaExpressionSyntax)
        {
            diagnostic.FixWithMessage(
                expression.ToString(),
                string.Format(StepUsageAnalyzer_AddProjectionFix_Fix, expression));
            return;
        }
        if (expression.Parent is LetClauseSyntax let)
        {
            var fix = $"from {let.Identifier.Text} in {expression}";
            diagnostic.FixWithMessage(fix, string.Format(StepUsageAnalyzer_AddProjectionFix_Fix, fix));
            return;
        }

        var continuation = expression.Parent switch
        {
            SimpleLambdaExpressionSyntax
            {
                Parent: ArgumentSyntax
                {
                    Parent.Parent: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax map }
                }
            } lambda when kind == "Map" => (Source: map.Expression, Name: lambda.Parameter.Identifier.Text),
            SelectClauseSyntax
            {
                Parent: QueryBodySyntax { Clauses.Count: 0, Continuation: null, Parent: QueryExpressionSyntax query }
            } when query.FromClause.Type is null => (
                Source: query.FromClause.Expression,
                Name: query.FromClause.Identifier.Text),
            _ => default
        };
        if (continuation.Source is not null)
        {
            var result = "stepResult";
            var names = new HashSet<string>(
                expression
                    .SyntaxTree.GetRoot(context.CancellationToken)
                    .DescendantTokens()
                    .Where(static token => token.IsKind(SyntaxKind.IdentifierToken))
                    .Select(static token => token.ValueText),
                StringComparer.Ordinal);
            while (names.Contains(result))
            {
                result += "_";
            }
            diagnostic.FixWithMessage(
                new FixSuggestion.KeepValue(
                    continuation.Source.ToString(),
                    continuation.Name,
                    expression.ToString(),
                    result),
                StepUsageAnalyzer_AddProjectionFix_Fix);
        }
    }

    private static bool IsInlineResult(
        SemanticModel model,
        ExpressionSyntax expression,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
        => SymbolExtensions.Unwrap(expression) switch
        {
            ConditionalExpressionSyntax conditional => IsInlineResult(
                model,
                conditional.WhenTrue,
                symbols,
                cancellationToken) && IsInlineResult(model, conditional.WhenFalse, symbols, cancellationToken),
            SwitchExpressionSyntax match => match.Arms.Count > 0
                && match.Arms.All(arm => IsInlineResult(model, arm.Expression, symbols, cancellationToken)),
            InvocationExpressionSyntax call => model.GetSymbolInfo(call, cancellationToken).Symbol
                is IMethodSymbol { Name: "Ok" or "Error" } method
                && method.ContainingType.IsDefinition(symbols.Flow),
            _ => false
        };

    private static bool ReturnsComputation(IMethodSymbol method, KnownTypeSymbols symbols)
        => CompositionOperations.IsComputation(
            GetNullableUnderlyingType(method.ReturnType) ?? method.ReturnType,
            symbols);

    private static bool IsLiftedFromEmptyNullable(IConversionOperation conversion, IMethodSymbol method)
    {
        var operand = conversion.Operand;
        var parameterType = method.Parameters[0].Type;
        return parameterType.IsValueType
            && GetNullableUnderlyingType(operand.Type) is { } operandType
            && SymbolEqualityComparer.Default.Equals(operandType, parameterType)
            && GetNullableUnderlyingType(conversion.Type) is not null
            && IsEmptyNullable(operand);
    }

    private static bool IsEmptyNullable(IOperation operand)
    {
        while (
            operand
                is IConversionOperation
            {
                Conversion: { Exists: true, IsUserDefined: false, MethodSymbol: null },
                OperatorMethod: null
            } conversion
            && GetNullableUnderlyingType(conversion.Type) is not null
            && GetNullableUnderlyingType(conversion.Operand.Type) is not null
        )
        {
            operand = conversion.Operand;
        }

        return operand
            is { ConstantValue: { HasValue: true, Value: null } }
                or IDefaultValueOperation
                or IObjectCreationOperation { Arguments.IsEmpty: true };
    }

    private static ITypeSymbol? GetNullableUnderlyingType(ITypeSymbol? type)
        => type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : null;
}
