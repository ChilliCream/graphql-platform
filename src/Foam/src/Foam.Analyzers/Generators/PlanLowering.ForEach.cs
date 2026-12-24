using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Generators;

internal sealed partial class PlanLowering
{
    private LoweredNode? WriteForEach(PlanOperationInfo node, string type, IReadOnlyList<Slot> scope, OperandInfo items)
    {
        var itemType = node.OperationType;
        if (itemType is null && node is ForEachOperationInfo { ComputedItemType: { } inferred })
        {
            itemType = inferred.Type;
        }

        var output = ValueType(node) ?? type;
        var unit = output == Unit;
        var bodyType =
            unit ? Unit
            : output.StartsWith(ForEachTypes.ArrayPrefix, StringComparison.Ordinal)
            && output.EndsWith(">", StringComparison.Ordinal)
                ? output.Substring(ForEachTypes.ArrayPrefix.Length, output.Length - ForEachTypes.ArrayPrefix.Length - 1)
            : null;
        if (itemType is null || bodyType is null)
        {
            return null;
        }

        var input = ForEachTypes.Enumerable(itemType);
        var boundary =
            source.WarningsEnabled && (items.Flags & OperandFlags.SuppressedNull) == 0
                ? new ExpressionAffixes("((", "))!")
                : default;
        var sourceNode = Scalar(new("ForEachSource", input, input), scope, items, node.MappedLocation, boundary);
        var limit = node is ForEachOperationInfo { LimitOperand: { } degree }
            ? Scalar(new("ParallelForEachLimit", "int", "int"), scope, degree, node.MappedLocation)
            : null;
        var item = Parameter(CSharpIdentifier.Escape(node.LocalNames[0]), itemType, node.MappedLocation) with
        {
            Declaration = node.LocalDeclarations[0]
        };
        var bodyNode = Lower(node.FlowChildren[0], bodyType, [.. scope, item]);
        if (bodyNode is null)
        {
            return null;
        }

        var loop =
            node.FlowKind == ParallelForEach
                ? Add(
                    new ParallelForEachNode(
                        sourceNode,
                        item,
                        bodyNode,
                        bodyType,
                        limit,
                        CollectResults: !unit,
                        node.FlowChildren[0].MappedLocation,
                        node.MappedLocation))
                : Add(
                    new ForEachNode(
                        sourceNode,
                        item,
                        bodyNode,
                        bodyType,
                        node.FlowChildren[0].MappedLocation,
                        node.MappedLocation));
        if (!unit)
        {
            return loop;
        }

        var results = Parameter(
            UniqueName("__results"),
            ForEachTypes.Result(Unit, collect: true)!,
            node.MappedLocation);
        var result = Add(new UnitNode(IsLocated: false, null));
        return AddSequence("Map", loop, results, result, (node.MappedLocation, null));
    }
}
