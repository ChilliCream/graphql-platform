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
            .ToLookup(static check => (check.Site, Fact: check.Fact!));
        var uncheckedValues = groups
            .SelectMany(static group => group)
            .Where(NeedsReport)
            .ToLookup(static check => (check.Fact, Value: check.Aliases[0]));
        foreach (var group in groups)
        {
            var (site, fact) = group.Key;
            var forwards = owner.RequiresResult.Contains(fact);
            var check = group.FirstOrDefault(check =>
                NeedsReport(check)
                && !uncheckedValues[(fact, check.Aliases[0])].Any(other => IsNestedCheck(other, check))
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
            const int maxPathLength = 80;
            if (text.Length > maxPathLength)
            {
                text = text.Substring(0, maxPathLength - 3).TrimEnd() + "...";
            }
            var line = (path.Lines.Start.Line + 1).ToString(CultureInfo.InvariantCulture);
            var template = (check.SkipsWhen && path == check.Path, path.Path == site.Path) switch
            {
                (true, true) => PlanAnalysis_ReportUncheckedResults_FoundSkippedWhen,
                (true, false) => PlanAnalysis_ReportUncheckedResults_FoundSkippedWhenInFile,
                (false, true) => PlanAnalysis_ReportUncheckedResults_Found,
                _ => PlanAnalysis_ReportUncheckedResults_FoundInFile
            };
            var found = string.Format(template, text, line, Path.GetFileName(path.Path));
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

        bool NeedsReport(PendingResultCheck check)
            => _state.ReportedResultChecks?.Contains(check.Identity) != true
            && (!owner.RequiresResult.Contains(check.Fact!) || !check.NamesResult(result.Value));
    }

    private static bool IsNestedCheck(PendingResultCheck inner, PendingResultCheck outer)
    {
        var innerCall = inner.PrivateCall ?? inner.Site;
        var outerCall = outer.PrivateCall ?? outer.Site;
        return innerCall == outerCall ? IsInside(inner.Site, outer.Site) : IsInside(innerCall, outerCall);

        static bool IsInside(LocationInfo inner, LocationInfo outer)
            => inner.Path == outer.Path && inner.Span != outer.Span && outer.Span.Contains(inner.Span);
    }
}
