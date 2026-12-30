using System.Collections.Immutable;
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
        Errors.ProofWithoutAnswer,
        Errors.InvalidExecuteResult,
        Errors.PrivateStepUsage,
        Errors.WrongConditionAttribute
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
                                    && IsComposition(method, block.IsGeneratedCode, symbols)))
                    {
                        return;
                    }

                    block.RegisterOperationAction(checkResultUse, s_resultUseKinds);
                });
            }
            if (symbols.StepMarker is { } marker)
            {
                start.RegisterSyntaxNodeAction(
                    context => PrivateStepUsage.AnalyzeFlowCall(context, symbols),
                    SyntaxKind.InvocationExpression);
                start.RegisterSyntaxNodeAction(
                    context => PrivateStepUsage.AnalyzeReference(context, symbols),
                    SyntaxKind.IdentifierName,
                    SyntaxKind.GenericName);
                start.RegisterSyntaxNodeAction(
                    context => PrivateStepUsage.AnalyzeRequires(context, symbols),
                    SyntaxKind.Attribute);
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
            if (StepExecution.FindPrivateLeaf(context, symbols, out var leaf) is
                { FailingPattern: null, Lambda: var lambda, ReturnsResult: true })
            {
                CheckLeafProjections(
                    context,
                    BoundLeafOutcomes.Read(context, lambda, symbols),
                    symbols,
                    leaf.ContainingType.GetStepIdentity().DisplayName + "." + leaf.Name);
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
            CheckLeafProjections(context, BoundLeafOutcomes.Read(context, contract, symbols), symbols);
        }
    }

    private static void CheckLeafProjections(
        SyntaxNodeAnalysisContext context,
        ImmutableArray<BoundLeafOutcomes.Outcome> outcomes,
        KnownTypeSymbols symbols,
        string? leafName = null)
    {
        foreach (var outcome in outcomes)
        {
            if (outcome.Kind == BoundLeafOutcomes.OutcomeKind.Valid
                && outcome.Expression is InvocationExpressionSyntax { ArgumentList.Arguments: { Count: 1 } args }
                && outcome.Method is { } target
                && !CompositionOperations.IsOkOfStep(target, symbols))
            {
                CheckProjection(context, args[0].Expression, target.Name, symbols, leafName: leafName);
            }
        }
    }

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
        Action<Diagnostic> reportProjection = diagnostic =>
        {
            if (!BranchTypeCheck.Covers(hints, diagnostic.Location.SourceSpan))
            {
                guardedValues.RecordProjection(diagnostic);
            }
        };
        SyntaxNode? acceptedUse = null;
        var severalAcceptedUses = false;
        if (OperationBinding.Read(context.SemanticModel, syntax, context.CancellationToken) is { } body)
        {
            foreach (var operation in body.Descendants())
            {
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
                    guardedValues.RecordResultUse(ResultUseDiagnostic(resultSite, owner));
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
                        CheckInvocation(context, call, method, marker, symbols, reportProjection);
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
            if (!IsStepExecute(method, symbols))
            {
                continue;
            }

            if (IsComposition(method, context.IsGeneratedCode, symbols)
                || context.Operation is IConversionOperation or ICoalesceOperation
                    && StepExecution.FindLeafContract(method, symbols) is { } contract
                    && context.Operation.SemanticModel is { } model
                    && site.FirstAncestorOrSelf<MethodDeclarationSyntax>() is { } execute
                    && BoundLeafOutcomes
                        .Read(model, execute, contract, symbols, context.CancellationToken)
                        .Any(outcome =>
                            outcome.Kind == BoundLeafOutcomes.OutcomeKind.Unclear
                            && outcome.Expression.Span == context.Operation.Syntax.Span
                        ))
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
            ? string.Format(StepUsageAnalyzer_CheckResultUse_GuideCast, type, expression)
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
            .What(string.Format(StepUsageAnalyzer_CheckProjection_What, site, owner))
            .Guide(advice ?? StepUsageAnalyzer_CheckResultUse_Fix)
            .BuildDiagnostic();

    private static void CheckInvocation(
        SyntaxNodeAnalysisContext context,
        InvocationExpressionSyntax call,
        IMethodSymbol method,
        INamedTypeSymbol marker,
        KnownTypeSymbols symbols,
        Action<Diagnostic> reportProjection)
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
                .What(string.Format(StepUsageAnalyzer_CheckInvocation_What, step, call))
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
                    string.Format(StepUsageAnalyzer_CheckInvocation_Fix, receiver));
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
        if (name == "Map"
            && args.Count == 1
            && SymbolExtensions.Unwrap(args[0].Expression) is LambdaExpressionSyntax lambda)
        {
            if (lambda.Body is ExpressionSyntax projection)
            {
                CheckProjection(context, projection, name, symbols, allowResultAdvice: true, reportProjection);
            }
            else if (lambda.Body is BlockSyntax block)
            {
                CheckMapBlock(context, block, symbols, reportProjection);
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

        var source = SymbolExtensions.ArgumentFor(call.ArgumentList.Arguments, 0, "source");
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
            .What(string.Format(StepUsageAnalyzer_CheckSelect_What, call, step))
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
                source);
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
        Action<Diagnostic> reportProjection)
    {
        foreach (var node in block.DescendantNodes())
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            switch (node)
            {
                case ExpressionSyntax expression
                    when expression is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax:
                    // The composition walk already checks local initializers.
                    if (expression.Parent
                        is not EqualsValueClauseSyntax { Parent.Parent.Parent: LocalDeclarationStatementSyntax })
                    {
                        CheckProjection(context, expression, "Map", symbols, reportProjection: reportProjection);
                    }
                    break;
                case ReturnStatementSyntax
                {
                    Expression: IdentifierNameSyntax or MemberAccessExpressionSyntax
                } statement:
                    CheckProjection(context, statement.Expression, "Map", symbols, reportProjection: reportProjection);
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
        Action<Diagnostic>? reportProjection = null,
        string? leafName = null)
    {
        expression = SymbolExtensions.Unwrap(expression);
        while (
            expression is PostfixUnaryExpressionSyntax suppression
            && suppression.IsKind(SyntaxKind.SuppressNullableWarningExpression)
        )
        {
            expression = SymbolExtensions.Unwrap(suppression.Operand);
            allowResultAdvice = false;
        }

        var typeInfo = context.SemanticModel.GetTypeInfo(expression, context.CancellationToken);
        var stepType =
            CompositionOperations.IsComputation(typeInfo.Type, symbols) || typeInfo.Type.IsDefinition(symbols.Failure)
                ? typeInfo.Type
                : FindComputationConversion(context, expression, typeInfo, symbols);
        if (stepType is not null)
        {
            var step = ((IMethodSymbol)context.ContainingSymbol!).ContainingType;
            var diagnostic = FoamDiagnosticBuilder
                .Create(Errors.UnexecutedStep, expression.GetLocation())
                .Step(leafName ?? step.TypeName())
                .What(
                    string.Format(
                        StepUsageAnalyzer_CheckProjection_What,
                        expression,
                        leafName ?? step.ToDisplayString()))
                .Found(string.Format(StepUsageAnalyzer_CheckProjection_Found, kind, stepType));
            AddProjectionFix(
                diagnostic,
                context,
                expression,
                kind,
                symbols,
                allowResultAdvice && typeInfo.Type.IsDefinition(symbols.Result));
            (reportProjection ?? context.ReportDiagnostic)(diagnostic.BuildDiagnostic());
            return;
        }

        // A projection widened to object can hide an unexecuted step in one arm.
        switch (expression)
        {
            case CastExpressionSyntax cast:
                CheckProjection(context, cast.Expression, kind, symbols, reportProjection: reportProjection);
                break;
            case BinaryExpressionSyntax conversion when conversion.IsKind(SyntaxKind.AsExpression):
                CheckProjection(context, conversion.Left, kind, symbols, reportProjection: reportProjection);
                break;
            case BinaryExpressionSyntax coalesce when coalesce.IsKind(SyntaxKind.CoalesceExpression):
                CheckProjection(context, coalesce.Left, kind, symbols, reportProjection: reportProjection);
                CheckProjection(context, coalesce.Right, kind, symbols, reportProjection: reportProjection);
                break;
            case ConditionalExpressionSyntax conditional:
                CheckProjection(context, conditional.WhenTrue, kind, symbols, reportProjection: reportProjection);
                CheckProjection(context, conditional.WhenFalse, kind, symbols, reportProjection: reportProjection);
                break;
            case SwitchExpressionSyntax match:
                foreach (var arm in match.Arms)
                {
                    CheckProjection(context, arm.Expression, kind, symbols, reportProjection: reportProjection);
                }
                break;
        }
    }

    private static ITypeSymbol? FindComputationConversion(
        SyntaxNodeAnalysisContext context,
        ExpressionSyntax expression,
        TypeInfo typeInfo,
        KnownTypeSymbols symbols)
    {
        var model = context.SemanticModel;
        var cancellationToken = context.CancellationToken;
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
        ExpressionSyntax expression,
        string kind,
        KnownTypeSymbols symbols,
        bool canContinueWithResult)
    {
        if (canContinueWithResult && IsInlineResult(context, expression, symbols))
        {
            diagnostic.Guide(
                kind == "Map"
                    ? StepUsageAnalyzer_AddProjectionFix_Guide
                    : StepUsageAnalyzer_AddProjectionFix_GuideQueryProjection);
            return;
        }

        diagnostic.Guide(StepUsageAnalyzer_AddProjectionFix_GuideReturnedStep);
        if (expression is not InvocationExpressionSyntax projected
            || context.SemanticModel.GetSymbolInfo(projected, context.CancellationToken).Symbol
                is not IMethodSymbol factory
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
        SyntaxNodeAnalysisContext context,
        ExpressionSyntax expression,
        KnownTypeSymbols symbols)
        => SymbolExtensions.Unwrap(expression) switch
        {
            ConditionalExpressionSyntax conditional => IsInlineResult(context, conditional.WhenTrue, symbols)
                && IsInlineResult(context, conditional.WhenFalse, symbols),
            SwitchExpressionSyntax match => match.Arms.Count > 0
                && match.Arms.All(arm => IsInlineResult(context, arm.Expression, symbols)),
            InvocationExpressionSyntax call => context
                .SemanticModel.GetSymbolInfo(call, context.CancellationToken)
                .Symbol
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
