using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Analysis;

internal sealed partial class PlanAnalysis
{
    private FlowResult AnalyzeWhenAll(WhenAllOperationInfo operation, FlowState state, Region region)
    {
        var resources = new SortedSet<string>?[operation.Children.Count];
        var result = AnalyzeIndependentBranches(
            operation,
            operation.Type,
            state,
            (child, branch, i) => _resources.AnalyzeConcurrentBranch(child, branch, region, out resources[i]));
        _resources.ReportSharedResources(operation, resources);
        return result;
    }

    // Every branch starts from the facts known before the group, and after success the facts of all of them hold.
    private static FlowResult AnalyzeIndependentBranches(
        PlanOperationInfo group,
        string? type,
        FlowState state,
        Func<PlanOperationInfo, FlowState, int, FlowResult> analyze)
    {
        var count = group.Children.Count;
        var nodes = new PlanOperationInfo[count];
        var values = new FlowValue[count];
        var branches = new FlowState[count];
        var types = new string?[count];
        var result = FlowResult.Leaf(group.Kind);
        var entry = state.ChildCalls;
        for (var i = 0; i < count; i++)
        {
            var child = group.Children[i];
            var branch = branches[i] = state.Fork();
            branch.PathStart = child.Location;
            var part = analyze(child, branch, i);
            nodes[i] = part.Node;
            values[i] = part.Value;
            types[i] = part.Value.Type;
            result.Include(part);
            result.CanSucceed &= part.CanSucceed;
        }

        if (result.CanSucceed)
        {
            var pending = state.ResultCheckIdentities();
            foreach (var branch in branches)
            {
                state.IncludeIndependentBranch(branch, entry);
                state.IncludeResultChecks(branch, branch.PathStart);
            }
            foreach (var branch in branches)
            {
                state.DropDischargedResultChecks(pending, branch);
            }
            state.DropEstablishedResultChecks();
        }
        result.Value = new(type ?? TupleItems.Format(types)) { TupleItems = values };
        result.Node = FlowOperationInfo.Create(group.Kind, null, new(nodes));
        return result;
    }

    private static void BindTuple(FlowState state, FlowValue tuple, PlanSyntaxInfo syntax)
    {
        var names = syntax.Locals;
        var discard = names.Count(static local => local.Name == "_") > 1;
        var values = tuple.TupleItems is { } items && items.Length == names.Count ? items : null;
        var pending = tuple.ResultTupleItems is { } checks && checks.Length == names.Count ? checks : null;
        var types = values is null && tuple.Type is { } type ? TupleItems.Types(type, names.Count) : null;
        var certain =
            values is null && tuple.CertainType is { } certainType ? TupleItems.Types(certainType, names.Count) : null;
        for (var i = 0; i < names.Count; i++)
        {
            if (!discard || names[i].Name != "_")
            {
                var value = values is not null
                    ? values[i]
                    : new FlowValue(types?[i])
                    {
                        HasDeclaredType = tuple.HasDeclaredType,
                        CertainType = certain?[i],
                        ResultCheckType =
                            pending?[i].ResultCheckType is { } itemType && itemType.DisplayName == types?[i]
                                ? itemType
                                : null
                    };
                if (pending is not null)
                {
                    state.AliasResultChecks(pending[i], value);
                }
                state.Bind(names[i], value);
            }
        }
    }
}
