using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Generators;

internal sealed partial class PlanLowering
{
    private Dictionary<CallSite, int> _callNumbers = [];

    // Lowering can write one authored call into several branches. All of them keep its number.
    private int CallNumber(PlanOperationInfo node)
        => ReadCallSite(node) is { } site && _callNumbers.TryGetValue(site, out var number) ? number : 0;

    /// <summary>
    /// Numbers the calls of each step from 1 in the order in which the author wrote them.
    /// </summary>
    private static Dictionary<CallSite, int> NumberCalls(PlanOperationInfo root)
    {
        var sites = new HashSet<CallSite>();
        Collect(root);
        var counts = new Dictionary<(string?, StepIdentityInfo), int>();
        var numbers = new Dictionary<CallSite, int>(sites.Count);
        // A chained call starts where its receiver starts, so the longer one of them is written later.
        foreach (var site in sites.OrderBy(static site => site.Span.Start).ThenBy(static site => site.Span.Length))
        {
            counts.TryGetValue((site.ExternAlias, site.Step), out var count);
            counts[(site.ExternAlias, site.Step)] = ++count;
            numbers.Add(site, count);
        }
        return numbers;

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

    private readonly record struct CallSite(string? ExternAlias, StepIdentityInfo Step, TextSpan Span);
}
