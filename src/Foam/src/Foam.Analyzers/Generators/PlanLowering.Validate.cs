using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

internal sealed partial class PlanLowering
{
    private LoweredNode? WriteValidate(PlanOperationInfo node, string type, IReadOnlyList<Slot> scope)
    {
        var count = node.FlowChildren.Count;
        if (TupleItems.Types(type, count) is not { } types)
        {
            return null;
        }

        var branches = new (string Type, LoweredNode Body)[count];
        for (var i = 0; i < count; i++)
        {
            if (Lower(node.FlowChildren[i], types[i], scope) is not { } body)
            {
                return null;
            }

            branches[i] = (types[i], body);
        }

        return Add(new ValidateNode(type, [.. branches], node.MappedLocation));
    }
}
