using System.Collections.Immutable;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Generators;

internal sealed partial class PlanLowering
{
    private Dictionary<CallSite, int> _callNumbers = [];

    // Lowering can write one authored call into several branches. All of them keep its number.
    private int CallNumber(PlanOperationInfo node)
        => ReadCallSite(node) is { } site && _callNumbers.TryGetValue(site, out var number) ? number : 0;

    private static Dictionary<CallSite, int> NumberCalls(PlanOperationInfo root)
    {
        var counts = new Dictionary<(string?, StepIdentityInfo), int>();
        var numbers = new Dictionary<CallSite, int>();
        foreach (var site in ReadCallSites(root))
        {
            numbers.Add(site, NextNumber(site, counts));
        }
        return numbers;
    }

    internal static Dictionary<StepIdentityInfo, CallNumbering> NumberPrivateCalls(
        ImmutableArray<PlanAnalysisInfo> plans,
        CancellationToken cancellationToken)
    {
        var numbers = new Dictionary<StepIdentityInfo, CallNumbering>();
        if (!plans.Any(static plan => plan.Output.Contract.PrivateOwnerArity is not null))
        {
            return numbers;
        }

        var bodies = new Dictionary<StepIdentityInfo, EquatableArray<CallSite>>();
        foreach (var plan in plans)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (plan.Output.Plan is not { } body)
            {
                continue;
            }

            var step = plan.Output.Contract.Identity;
            var sites = ReadCallSites(body);
            if (step.PrivateOwnerArity is not null
                || sites.Any(static site => site.Step.PrivateOwnerArity is not null))
            {
                bodies[step] = sites;
            }
        }

        foreach (var step in bodies.Keys)
        {
            if (step.PrivateOwnerArity is null)
            {
                NumberBody(step, [], caller: null);
            }
        }
        return numbers;

        void NumberBody(StepIdentityInfo step, Dictionary<(string?, StepIdentityInfo), int> counts, string? caller)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!bodies.TryGetValue(step, out var sites) || numbers.ContainsKey(step))
            {
                return;
            }

            numbers.Add(step, default);
            var body = ImmutableArray.CreateBuilder<NumberedCall>();
            foreach (var site in sites)
            {
                if (site.Step.PrivateOwnerArity is not null)
                {
                    // A private method has one authored body, expanded at its first call.
                    NumberBody(site.Step, counts, step.PrivateOwnerArity is null ? null : step.Name);
                }
                else
                {
                    body.Add(new(site, NextNumber(site, counts)));
                }
            }
            numbers[step] = new(new(body.DrainToImmutable()), caller);
        }
    }

    private static int NextNumber(CallSite site, Dictionary<(string?, StepIdentityInfo), int> counts)
    {
        var key = (site.ExternAlias, site.Step);
        counts.TryGetValue(key, out var count);
        counts[key] = ++count;
        return count;
    }

    internal static EquatableArray<CallSite> ReadCallSites(PlanOperationInfo root)
    {
        var sites = new HashSet<CallSite>();
        Collect(root);
        // A chained call starts where its receiver starts, so the longer one of them is written later.
        return new(sites.OrderBy(static site => site.Span.Start).ThenBy(static site => site.Span.Length));

        void Collect(PlanOperationInfo node)
        {
            if (ReadCallSite(node) is { } site)
            {
                sites.Add(site);
            }
            foreach (var child in node.FlowChildren)
            {
                Collect(child);
            }
        }
    }

    private static CallSite? ReadCallSite(PlanOperationInfo node)
        => node is { Call: { IsInvalid: false } call, Site: { } span } ? new(call.ExternAlias, call.Step, span) : null;

    internal readonly record struct CallSite(string? ExternAlias, StepIdentityInfo Step, TextSpan Span);

    internal readonly record struct NumberedCall(CallSite Site, int Number);

    internal readonly record struct CallNumbering(EquatableArray<NumberedCall> Calls, string? PrivateCaller);
}
