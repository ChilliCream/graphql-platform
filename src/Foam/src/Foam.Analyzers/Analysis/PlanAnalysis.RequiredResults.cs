using System.Globalization;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analysis;

internal sealed partial class PlanAnalysis
{
    private void ReportUncheckedResults(StepContract owner, FlowState state, FlowResult result)
    {
        if (!result.CanSucceed
            || !state.HasResultChecks
            || owner.PrivateOwnerArity is not null
            || _state.Diagnostics.Any(static diagnostic => Errors.IsPlanBindingError(diagnostic.DescriptorId)))
        {
            return;
        }

        var groups = state
            .ResultChecks.Where(static check => check.Fact is not null)
            .GroupBy(static check => (check.Site, Fact: check.Fact!));
        foreach (var group in groups)
        {
            var (site, fact) = group.Key;
            if (_state.UnnamedResultCheckFacts?.Contains(fact) == true)
            {
                continue;
            }
            var forwards = owner.RequiresResult.Contains(fact);
            var check = group.FirstOrDefault(check =>
                _state.ReportedResultChecks?.Contains(check.Identity) != true
                && (!forwards || !check.NamesResult(result.Value))
            );
            if (check is null)
            {
                continue;
            }

            var condition = PlanAnalysisState.DisplayType(fact);
            var guide = string.Format(PlanAnalysis_ReportUncheckedResults_Guide, condition);
            if (forwards)
            {
                guide +=
                    " " + string.Format(PlanAnalysis_ReportUncheckedResults_AlreadyForwarding, condition, owner.Name);
            }
            else if (_state.ContainingStep.Shape.Message is null
                && group.All(check => check.NamesResult(result.Value)))
            {
                guide += " " + string.Format(PlanAnalysis_ReportUncheckedResults_Forward, condition, owner.Name);
            }

            var preferCall =
                check.PrivateCall is not null
                && _state.ResultCheckCalls?.TryGetValue(group.Key, out var calls) == true
                && calls.Count > 1
                && calls.Any(call => !group.Any(check => check.PrivateCall == call));
            var path = (preferCall ? check.PrivateCall : null) ?? check.Path ?? result.SuccessEnd ?? check.Site;
            var text = _state.AuthoredText(path) ?? _privateBodies?.AuthoredText(path);
            if (text is null)
            {
                path = check.Site;
                text = check.Call;
            }
            var line = (path.Lines.Start.Line + 1).ToString(CultureInfo.InvariantCulture);
            var found =
                path.Path == site.Path
                    ? string.Format(PlanAnalysis_ReportUncheckedResults_Found, text, line)
                    : string.Format(
                        PlanAnalysis_ReportUncheckedResults_FoundInFile,
                        text,
                        line,
                        Path.GetFileName(path.Path));
            _state.Diagnostics.Add(
                FoamDiagnosticBuilder
                    .Create(Errors.UncheckedResult, site)
                    .Step(owner.DisplayName)
                    .Fact(fact)
                    .What(string.Format(PlanAnalysis_ReportUncheckedResults_What, check.Call, condition, owner.Name))
                    .Found(found)
                    .Guide(guide)
                    .Avoid(string.Format(PlanAnalysis_ReportUncheckedResults_Avoid, check.Step))
                    .At(path.ToLocation())
                    .Build());
        }
    }
}
