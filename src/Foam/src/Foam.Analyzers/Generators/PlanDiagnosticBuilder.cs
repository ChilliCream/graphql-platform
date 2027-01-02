using Foam.Analyzers.Analysis;
using Foam.Analyzers.Analyzers;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Formats diagnostics for compositions that cannot be lowered into a plan.
/// </summary>
internal static class PlanDiagnosticBuilder
{
    public static DiagnosticInfo Build(StepIdentityInfo step, PlanNodeRejectionInfo rejection, Location location)
    {
        var tree = location.SourceTree;
        var root = tree?.GetRoot();
        var node = root?.FindNode(location.SourceSpan, getInnermostNodeForTie: true);
        var expression = node is null ? rejection.Reason : DiagnosticSource.Quote(node);
        var owner = step.DisplayName;
        var directive =
            root?.FindTrivia(location.SourceSpan.Start, findInsideTrivia: true).GetStructure()
            ?? node?.DescendantTrivia()
                .FirstOrDefault(trivia => trivia.IsDirective && trivia.Span == location.SourceSpan)
                .GetStructure();
        var diagnostic = rejection.Reason switch
        {
            "FOAM308" when rejection.Detail is { } value => HandlerRules.InvalidOrElse(
                location,
                expression,
                owner,
                value),
            "unresolved factory construction" when rejection.Detail is { } example => FoamDiagnosticBuilder
                .Create(Errors.UnexpectedOperation, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatTypeArguments, expression, owner))
                .Guide(string.Format(PlanDiagnosticBuilder_Build_GuideUnknownFactoryArguments, example)),
            "verified factory type arguments" when rejection.Detail is { } example => FoamDiagnosticBuilder
                .Create(Errors.UnexpectedOperation, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatTypeArguments, expression, owner))
                .Guide(string.Format(PlanDiagnosticBuilder_Build_GuideKnownFactoryArguments, example)),
            "unverified imported wrapper construction" => FoamDiagnosticBuilder
                .Create(Errors.UnexpectedOperation, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatTypeArguments, expression, owner))
                .Found(PlanDiagnosticBuilder_Build_FoundUnverifiedFactory)
                .Guide(PlanDiagnosticBuilder_Build_GuideImportedWrapper),
            "unresolved factory construction" => FoamDiagnosticBuilder
                .Create(Errors.UnexpectedOperation, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatUnverifiedFactory, expression, owner))
                .Found(PlanDiagnosticBuilder_Build_FoundUnverifiedFactory)
                .Guide(PlanDiagnosticBuilder_Build_GuideUnverifiedFactory),
            "unknown type argument" when rejection.Detail is { } unknown => FoamDiagnosticBuilder
                .Create(Errors.UnexpectedOperation, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatUnknownTypeArgument, unknown, expression, owner))
                .Found(PlanDiagnosticBuilder_Build_FoundUnknownTypeArgument)
                .Guide(string.Format(PlanDiagnosticBuilder_Build_GuideUnknownTypeArgument, unknown)),
            PlanNodeSemanticInspector.AuthoredBindingError => FoamDiagnosticBuilder
                .Create(Errors.UnexpectedOperation, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatGroupBinding, expression, owner))
                .Guide(
                    node is InvocationExpressionSyntax
                        ? PlanDiagnosticBuilder_Build_GuideGroupCall
                        : PlanDiagnosticBuilder_Build_GuideGroupMethod),
            "statements before return" => Statements(location, node, owner),
            "step-returning helper" => FoamDiagnosticBuilder
                .Create(Errors.StepReturningHelper, location)
                .What(
                    string.Format(
                        PlanDiagnosticBuilder_Build_WhatStepHelper,
                        owner,
                        node is InvocationExpressionSyntax call ? DiagnosticSource.Quote(call.Expression) : expression))
                .Guide(PlanDiagnosticBuilder_Build_GuideStepHelper),
            ComputedPlanTypes.DynamicStepRejection => FoamDiagnosticBuilder
                .Create(Errors.DynamicallyBuiltStep, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatDynamicSteps, owner, expression))
                .Found(string.Format(PlanDiagnosticBuilder_Build_FoundDynamicSteps, expression))
                .Guide(string.Format(PlanDiagnosticBuilder_Build_GuideDynamicSteps, rejection.Detail ?? "T"))
                .Avoid(PlanDiagnosticBuilder_Build_AvoidDynamicSteps),
            "method syntax or directives" when directive is DirectiveTriviaSyntax => FoamDiagnosticBuilder
                .Create(Errors.DirectiveInsideComposition, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatDirective, owner))
                .Found(string.Format(PlanDiagnosticBuilder_Build_FoundDirective, directive))
                .Guide(PlanDiagnosticBuilder_Build_GuideDirective),
            "method syntax or directives" => FoamDiagnosticBuilder
                .Create(Errors.DirectiveInsideComposition, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatUnsupportedBody, owner))
                .Guide(PlanDiagnosticBuilder_Build_GuideUnsupportedBody),
            ForEachTypes.MissingItem => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatUnsupportedExpression, owner, expression))
                .Found(string.Format(PlanDiagnosticBuilder_Build_FoundMissingItemType, rejection.Detail))
                .Guide(PlanDiagnosticBuilder_Build_GuideMissingItemType),
            ForEachTypes.DynamicItem => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatUnsupportedExpression, owner, expression))
                .Found(string.Format(PlanDiagnosticBuilder_Build_FoundDynamicItem, rejection.Detail))
                .Guide(PlanDiagnosticBuilder_Build_GuideDynamicItem),
            "unresolved Ok argument" => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatUnsupportedExpression, owner, expression))
                .Found(PlanDiagnosticBuilder_Build_FoundUnresolvedOk)
                .Guide(
                    rejection.Detail is { } form
                        ? string.Format(PlanDiagnosticBuilder_Build_GuideUnresolvedOkWithForm, form)
                        : PlanDiagnosticBuilder_Build_GuideUnresolvedOk),
            ComputedPlanTypes.OkValueRejection => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatUnsupportedExpression, owner, expression))
                .Found(string.Format(PlanDiagnosticBuilder_Build_FoundInvalidOkValue, rejection.Detail))
                .Guide(
                    rejection.Detail == "void"
                        ? PlanDiagnosticBuilder_Build_GuideVoid
                        : PlanDiagnosticBuilder_Build_GuideTypeArgument),
            ComputedPlanTypes.RefStructRejection => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatRefStruct, owner, expression))
                .Found(string.Format(PlanDiagnosticBuilder_Build_FoundRefStruct, expression, rejection.Detail))
                .Guide(PlanDiagnosticBuilder_Build_GuideRefStruct),
            "projection binding error" => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatUnsupportedExpression, owner, expression))
                .Found(PlanDiagnosticBuilder_Build_FoundInvalidProjection)
                .Guide(PlanDiagnosticBuilder_Build_GuideInvalidProjection),
            "projection writes slot" => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatUnsupportedExpression, owner, expression))
                .Found(string.Format(PlanDiagnosticBuilder_Build_FoundProjectionWritesSlot, rejection.Detail))
                .Guide(PlanDiagnosticBuilder_Build_GuideProjectionWritesSlot),
            "expression writes slot" => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatUnsupportedExpression, owner, expression))
                .Found(string.Format(PlanDiagnosticBuilder_Build_FoundExpressionWritesSlot, rejection.Detail))
                .Guide(PlanDiagnosticBuilder_Build_GuideExpressionWritesSlot),
            "value outside the copy" => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatOutOfScopeRead, owner, rejection.Detail))
                .Found(string.Format(PlanDiagnosticBuilder_Build_FoundOutOfScopeRead, rejection.Detail))
                .Guide(string.Format(PlanDiagnosticBuilder_Build_GuideOutOfScopeRead, rejection.Detail)),
            "expression hides slot" => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatHiddenSlot, owner))
                .Found(string.Format(PlanDiagnosticBuilder_Build_FoundHiddenSlot, rejection.Detail, rejection.Detail))
                .Guide(string.Format(PlanDiagnosticBuilder_Build_GuideRenameVariable, rejection.Detail)),
            "projection hides slot" => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatProjectionHidesSlot, owner))
                .Found(
                    string.Format(
                        PlanDiagnosticBuilder_Build_FoundProjectionHidesSlot,
                        rejection.Detail,
                        rejection.Detail))
                .Guide(string.Format(PlanDiagnosticBuilder_Build_GuideRenameVariable, rejection.Detail)),
            TypeNameDiagnostic.FileLocal or TypeNameDiagnostic.Anonymous or TypeNameDiagnostic.Dynamic =>
                TypeNameDiagnostic.Build(location, owner, rejection.Reason, rejection.Detail),
            "unnameable computed value" => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatUnsupportedExpression, owner, expression))
                .Found(PlanDiagnosticBuilder_Build_FoundUnnamedType)
                .Guide(PlanDiagnosticBuilder_Build_GuideUnnamedType),
            ComputedPlanTypes.ChildValueRejection => FoamDiagnosticBuilder
                .Create(Errors.UnmatchedArgument, location)
                .What(
                    string.Format(
                        PlanDiagnosticBuilder_Build_WhatValueTypeChild,
                        node?.Ancestors()
                            .FirstOrDefault(static item =>
                                item is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax
                            ),
                        expression))
                .Found(string.Format(PlanDiagnosticBuilder_Build_FoundValueTypeChild, rejection.Detail))
                .Guide(PlanDiagnosticBuilder_Build_GuideValueTypeChild),
            ComputedPlanTypes.GuessedTypeRejection => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatUnsupportedExpression, owner, expression))
                .Found(PlanDiagnosticBuilder_Build_FoundGuessedType)
                .Guide(string.Format(PlanDiagnosticBuilder_Build_GuideGuessedType, rejection.Detail, expression)),
            FailingPattern.Rejection => FailingPattern.Reject(location, owner, expression),
            "no liftable composition" => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatMissingPlan, owner))
                .Guide(string.Format(PlanDiagnosticBuilder_Build_GuideMissingPlan, owner)),
            "callee has no liftable plan" => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatUnsupportedExpression, owner, expression))
                .Found(PlanDiagnosticBuilder_Build_FoundMissingChildPlan)
                .Guide(PlanDiagnosticBuilder_Build_GuideMissingChildPlan),
            _ => FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, location)
                .What(string.Format(PlanDiagnosticBuilder_Build_WhatUnsupportedExpression, owner, expression))
                .Found(
                    node is null
                        ? string.Format(PlanDiagnosticBuilder_Build_FoundReason, rejection.Reason)
                        : string.Format(PlanDiagnosticBuilder_Build_FoundUnsupportedSyntax, node.Kind()))
                .Guide(PlanDiagnosticBuilder_Build_GuideUnsupportedSyntax)
                .Avoid(PlanDiagnosticBuilder_Build_AvoidUnsupportedSyntax)
        };
        return diagnostic.Step(owner).PlanRejection(rejection.Reason, owner).Build();
    }

    private static FoamDiagnosticBuilder Statements(Location location, SyntaxNode? node, string step)
    {
        var statement = node is null ? null : DiagnosticSource.Quote(node);
        var diagnostic = FoamDiagnosticBuilder
            .Create(Errors.StatementsBeforeCompositionReturn, location)
            .What(string.Format(PlanDiagnosticBuilder_Statements_What, step))
            .Guide(PlanDiagnosticBuilder_Statements_Guide);
        if (node?.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Body?.Statements.LastOrDefault()
            is ReturnStatementSyntax { Expression: { } returned })
        {
            var result = DiagnosticSource.Quote(returned);
            diagnostic.Found(string.Format(PlanDiagnosticBuilder_Statements_FoundWithReturn, statement, result));
        }
        else if (node is not null)
        {
            diagnostic.Found(string.Format(PlanDiagnosticBuilder_Statements_FoundWithoutReturn, statement));
        }
        return diagnostic;
    }
}
