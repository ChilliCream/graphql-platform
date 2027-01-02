using Foam.Analyzers.Models;

namespace Foam.Analyzers.Analysis;

internal sealed partial class PlanAnalysis
{
    private FlowResult AnalyzeValidate(ValidateOperationInfo operation, FlowState state, Region region)
    {
        var entry = state.ChildCalls;
        var runsChild = false;
        var collectsChildErrors = false;
        var diagnosticStart = _state.Diagnostics.Count;
        // The branches run one after the other, so they can share a resource.
        var result = AnalyzeIndependentBranches(
            operation,
            operation.Type,
            state,
            (child, branch, _) =>
            {
                var part = Analyze(child, branch, region);
                runsChild |= branch.ChildCalls != entry;
                collectsChildErrors |= part.HasOpenChildErrors && part.HasOpenErrors;
                return part;
            });
        _recovery.ReportValidateWithoutErrors(operation, result, diagnosticStart);
        if (collectsChildErrors)
        {
            _state.Diagnostics.Add(_recovery.CollectedChildErrors(operation));
        }
        RecoveryAnalysis.CollectErrors(result, operation.Error, runsChild);
        return result;
    }
}
