using System.Globalization;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

internal sealed partial class PlanLowering
{
    private LoweredNode? WriteWhenAll(PlanOperationInfo node, string type, IReadOnlyList<Slot> scope)
    {
        var count = node.FlowChildren.Count;
        if (TupleItems.Types(type, count) is not { } types)
        {
            return null;
        }

        var branches = new (string Type, LoweredNode Body)[count];
        for (var i = 0; i < count; i++)
        {
            if (Lower(node.FlowChildren[i], types[i], scope) is not { } branch)
            {
                return null;
            }

            branches[i] = (types[i], branch);
        }

        return Add(new WhenAllNode(type, [.. branches], node.MappedLocation));
    }

    private static IEnumerable<Slot> TupleSlots(
        Slot tuple,
        (EquatableArray<string> Names, EquatableArray<int> Declarations) locals,
        string[] types)
    {
        var (names, declarations) = locals;
        var discard = names.Count(static name => name == "_") > 1;
        for (var i = 0; i < names.Count; i++)
        {
            if (!discard || names[i] != "_")
            {
                yield return new(CSharpIdentifier.Escape(names[i]), types[i], tuple.Field)
                {
                    Declaration = declarations[i],
                    Tuple = tuple,
                    Item = ".Item" + (i + 1).ToString(CultureInfo.InvariantCulture)
                };
            }
        }
    }
}
