using System.Collections.Immutable;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Keeps private bodies available while linking the operations that call them.
/// </summary>
internal sealed class PrivatePlanBodies(Compilation? compilation, CancellationToken cancellationToken)
{
    private readonly Dictionary<(StepIdentityInfo, int), (BoundPlan Plan, ForEachSourceBinding? Types)> _bodies = [];

    public void Add(BoundPlan plan, IReadOnlyDictionary<StepIdentityInfo, StepContract> completed)
    {
        var identity = plan.Owner.Contract.Identity;
        _bodies.Add((identity, 0), (plan, plan.BindLinkedTypes(compilation, cancellationToken)));
        foreach (var (index, construction) in plan.PrivateConstructions)
        {
            var body = construction.WithCompletedContracts(completed);
            _bodies.Add((identity, index), (body, body.BindLinkedTypes(compilation, cancellationToken)));
        }
    }

    public (BoundPlan? Plan, ForEachSourceBinding? Types) Find(StepIdentityInfo identity, int construction)
        => _bodies.TryGetValue((identity, construction), out var body) ? body : default;

    public string? AuthoredText(LocationInfo location)
    {
        foreach (var (plan, _) in _bodies.Values)
        {
            if (DiagnosticChoices.AuthoredText(plan.Owner, location) is { } text)
            {
                return DiagnosticSource.Quote(text);
            }
        }
        return null;
    }

    public static bool IsContextDiagnostic(DiagnosticInfo diagnostic)
        => diagnostic.DescriptorId == Errors.MissingInputCondition.Id
        || diagnostic.DescriptorId == Errors.MissingScope.Id
        || diagnostic.DescriptorId == Errors.MissingScopedResource.Id
        || diagnostic.DescriptorId == Errors.SharedConcurrentResource.Id;

    public static (LocationInfo Site, string Id, string Fact) DiagnosticSite(DiagnosticInfo diagnostic)
        => (
            diagnostic.Location,
            diagnostic.DescriptorId,
            diagnostic.Resource ?? diagnostic.Properties.ToRoslyn(diagnostic.DescriptorId)["foam.fact"] ?? "");

    public static void UseCallSiteAnalysis(ImmutableArray<PlanAnalysisInfo>.Builder results)
    {
        var checkedBodies = new HashSet<StepIdentityInfo>();
        var reported = new HashSet<(LocationInfo Site, string Id, string Fact)>();
        var answers = new Dictionary<StepIdentityInfo, HashSet<CountedAnswerInfo>>();
        foreach (var result in results)
        {
            if (result.Output.Contract.PrivateOwnerArity is null)
            {
                reported.UnionWith(result.Diagnostics.Where(IsContextDiagnostic).Select(DiagnosticSite));
            }
            if (!result.Output.Contract.IsPlanUnavailable
                && result.Output.Plan is not null
                && !result.Diagnostics.Any(static diagnostic => Errors.IsPlanBindingError(diagnostic.DescriptorId)))
            {
                checkedBodies.UnionWith(result.CheckedPrivateBodies);
                foreach (var (owner, answer) in result.PrivateAnswers)
                {
                    if (!answers.TryGetValue(owner, out var sites))
                    {
                        answers.Add(owner, sites = []);
                    }
                    sites.Add(answer);
                }
            }
        }
        for (var i = 0; i < results.Count; i++)
        {
            var result = results[i];
            var owner = result.Output.Contract.Identity;
            if (owner.PrivateOwnerArity is not null && result.Diagnostics.Count != 0)
            {
                var checkedAtCall = checkedBodies.Contains(owner);
                var diagnostics = new List<DiagnosticInfo>();
                var rejectedOwner = new List<DiagnosticInfo>();
                foreach (var diagnostic in result.Diagnostics)
                {
                    if (checkedAtCall
                        && owner.Arity != 0
                        && diagnostic.DescriptorId == Errors.OpenConditionType.Id)
                    {
                        continue;
                    }
                    if (!IsContextDiagnostic(diagnostic))
                    {
                        diagnostics.Add(diagnostic with { PrivateBodySite = true });
                    }
                    else if (!reported.Contains(DiagnosticSite(diagnostic)))
                    {
                        (checkedAtCall ? rejectedOwner : diagnostics).Add(diagnostic);
                    }
                }
                result = result with { Diagnostics = new(diagnostics), RejectedOwnerDiagnostics = new(rejectedOwner) };
            }
            if (answers.TryGetValue(owner, out var sitesToCheck))
            {
                result = result with
                {
                    Output = result.Output with
                    {
                        CountedAnswers = new(result.Output.CountedAnswers.Concat(sitesToCheck).Distinct())
                    }
                };
            }
            results[i] = result;
        }
    }
}
