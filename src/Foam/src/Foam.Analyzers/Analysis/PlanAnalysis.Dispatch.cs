using Foam.Analyzers.Models;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Analysis;

internal sealed partial class PlanAnalysis
{
    public override FlowResult VisitCall(CallOperationInfo node, FlowSite site)
    {
        var diagnosticStart = _state.Diagnostics.Count;
        var called = _calls.AnalyzeCall(node, site.State, site.Region);
        _recovery.ReportRetryThatNeverRetries(node, called, diagnosticStart);
        return called;
    }

    public override FlowResult VisitHandwrittenCall(HandwrittenCallOperationInfo node, FlowSite site)
    {
        _state.HasUnknownServices = true;
        var opaqueCall = FlowResult.Leaf(Call, node.Name, new FlowValue(node.Type));
        opaqueCall.HasOpenErrors = true;
        opaqueCall.MessageErrorSource = MessageErrorSource.UnknownCall;
        if (_state.ContainingStep.Shape.Message is not null)
        {
            opaqueCall.UnknownErrorCall = _state.AuthoredText(node.Location) ?? node.Name;
        }
        return opaqueCall;
    }

    public override FlowResult VisitResultCall(ResultCallOperationInfo node, FlowSite site)
    {
        var value = new FlowValue(node.ItemType, valueType: node.ItemStaticType) { HasDeclaredType = true };
        var result = FlowResult.Leaf(ResultCall, value: value);
        if (node.HasOpenOutcomeErrors)
        {
            result.HasOpenErrorContract = true;
            result.HasUnknownCalleeErrors = true;
        }

        if (node.HasRejectedOutcome)
        {
            _state.HasUnreliableErrors = true;
            result.HasUnknownCalleeErrors = true;
            result.MessageErrorSource = MessageErrorSource.InvalidCallee;
        }

        foreach (var error in node.Errors)
        {
            result.Errors.Add(error.Name);
            result.AddErrorType(error.AtExposure(_state.ContainingStep.Shape.Visibility, node.Location));
        }
        return result;
    }

    public override FlowResult VisitVariable(VariableOperationInfo node, FlowSite site)
        => _calls.AnalyzeVariable(node, site.State.Lookup(node.Name), site.State, site.Region);

    public override FlowResult VisitSequence(SequenceOperationInfo node, FlowSite site)
        => AnalyzeSequence(node, site.State, site.Region);

    public override FlowResult VisitQueryClause(QueryClauseOperationInfo node, FlowSite site)
    {
        if (_state.PrivateCall is null && node.SelectedStep is { } selection)
        {
            (_state.SelectedSteps ??= []).Add(selection);
        }

        var clause = Analyze(node.Children[0], site.State, site.Region);
        site.State.Bind(node, clause.Value);
        clause.Node = FlowOperationInfo.Create(node.Kind, node.Binding, new([clause.Node]));
        return clause;
    }

    public override FlowResult VisitProjection(ProjectionOperationInfo node, FlowSite site)
    {
        var declared = node.Syntax is { Locals: { Count: 1 } locals } ? site.State.Lookup(locals[0].Reference) : null;
        var projected = declared ?? ReadProjectedValue(node, site.State);
        if (node.AnswerCall is { } call && ReadAnswer(call, site.State) is { } proofs)
        {
            projected = projected.WithAnswerProofs(proofs);
        }
        site.State.Bind(node, projected);
        return FlowResult.Leaf(node.Kind, node.Binding, projected);
    }

    // Only a check needs the linked type. The value has no type name, because lowering computes the one that it writes.
    private FlowValue ReadProjectedValue(ProjectionOperationInfo node, FlowState state)
    {
        var value = ReadValue(node.Projection, node.Name, state);
        if (node.LinkedSource is not { } source || !_state.Plan.ChecksValues)
        {
            return value ?? new(null);
        }

        // The pattern variables of a switch arm that name the whole subject are one object. A struct is copied, and an
        // 'int?' becomes an 'int'.
        var (type, isDeclared) = _linkedTypes?.ReadValue(source, state) ?? default;
        return new(null, valueType: type, identity: type is { IsReferenceType: true } ? value?.Identity : null)
        {
            HasDeclaredType = isDeclared
        };
    }

    public override FlowResult VisitFail(FailOperationInfo node, FlowSite site) => AnalyzeFail(node);

    public override FlowResult VisitFailureRead(FailureReadOperationInfo node, FlowSite site)
        => _recovery.ReadFailure(node.Binding, node.MappedSourceBinding);

    public override FlowResult VisitContinuation(ContinuationOperationInfo node, FlowSite site)
        => AnalyzeBind(node, site.State, site.Region);

    public override FlowResult VisitRecovery(RecoveryOperationInfo node, FlowSite site)
        => AnalyzeRecovery(node, site.State, site.Region);

    public override FlowResult VisitChoice(ChoiceOperationInfo node, FlowSite site)
        => AnalyzeBranches(node, site.State, site.Region);

    public override FlowResult VisitProvide(ProvideOperationInfo node, FlowSite site)
        => _resources.AnalyzeProvide(node, site.State, site.Region);

    public override FlowResult VisitUsing(UsingOperationInfo node, FlowSite site)
        => _resources.AnalyzeUsing(node, site.State, site.Region);

    public override FlowResult VisitForEach(ForEachOperationInfo node, FlowSite site)
        => AnalyzeForEach(node, site.State, site.Region);

    public override FlowResult VisitWhenAll(WhenAllOperationInfo node, FlowSite site)
        => AnalyzeWhenAll(node, site.State, site.Region);

    public override FlowResult VisitValidate(ValidateOperationInfo node, FlowSite site)
        => AnalyzeValidate(node, site.State, site.Region);

    public override FlowResult VisitFinally(FinallyOperationInfo node, FlowSite site)
        => _resources.AnalyzeFinally(node, site.State, site.Region);

    public override FlowResult VisitWhen(WhenOperationInfo node, FlowSite site)
        => AnalyzeWhen(node, site.State, site.Region);

    public override FlowResult VisitIfNull(IfNullOperationInfo node, FlowSite site)
        => AnalyzeIfNull(node, site.State, site.Region);

    public override FlowResult VisitUnknown(UnknownOperationInfo node, FlowSite site) => AnalyzeUnsupported(node);

    // Analysis builds this record itself and never analyzes it.
    public override FlowResult VisitFlow(FlowOperationInfo node, FlowSite site)
        => _state.UnsupportedExpression(node, node.Kind.ToString(), node.Kind.ToString());
}
