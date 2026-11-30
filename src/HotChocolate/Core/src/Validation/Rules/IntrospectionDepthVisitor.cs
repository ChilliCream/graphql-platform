using HotChocolate.Language;
using HotChocolate.Language.Visitors;
using HotChocolate.Types;
using HotChocolate.Types.Introspection;
using HotChocolate.Utilities;

namespace HotChocolate.Validation.Rules;

/// <summary>
/// This rules ensures that recursive introspection fields cannot be used
/// to create endless cycles.
/// </summary>
internal sealed class IntrospectionDepthVisitor : TypeDocumentValidatorVisitor
{
    private readonly (FieldCoordinate Coordinate, ushort MaxAllowed)[] _limits =
    [
        (new FieldCoordinate("__Type", "fields"), 1),
        (new FieldCoordinate("__Type", "inputFields"), 1),
        (new FieldCoordinate("__Type", "interfaces"), 1),
        (new FieldCoordinate("__Type", "possibleTypes"), 1),
        (new FieldCoordinate("__Type", "ofType"), 16),
    ];

    protected override ISyntaxVisitorAction Enter(
        DocumentNode node,
        IDocumentValidatorContext context)
    {
        context.FieldDepth.Initialize(_limits);
        return base.Enter(node, context);
    }

    protected override ISyntaxVisitorAction Enter(
        FieldNode node,
        IDocumentValidatorContext context)
    {
        if (IntrospectionFields.TypeName.EqualsOrdinal(node.Name.Value))
        {
            return Skip;
        }

        if (context.Types.TryPeek(out var type)
            && type.NamedType() is IComplexOutputType ot
            && ot.Fields.TryGetField(node.Name.Value, out var of))
        {
            // we are only interested in fields if the root field is either
            // __type or __schema.
            if (context.OutputFields.Count == 0
                && !of.IsIntrospectionField)
            {
                return Skip;
            }

            if (!context.FieldDepth.Add(of.Coordinate))
            {
                context.ReportMaxIntrospectionDepthOverflow(node);
                return Break;
            }

            context.OutputFields.Push(of);
            context.Types.Push(of.Type);
            return Continue;
        }

        context.UnexpectedErrorsDetected = true;
        return Skip;
    }

    protected override ISyntaxVisitorAction VisitChildren(
        FragmentSpreadNode node,
        IDocumentValidatorContext context)
    {
        var fieldDepthTracker = context.FieldDepth;
        var fragmentName = node.Name.Value;

        if (!fieldDepthTracker.IsFragmentMeasured(fragmentName))
        {
            if (!context.Fragments.TryGetValue(fragmentName, out var fragment)
                || !context.VisitedFragments.Add(fragmentName))
            {
                return DefaultAction;
            }

            fieldDepthTracker.BeginFragment();

            if (Visit(fragment, node, context).IsBreak())
            {
                return Break;
            }

            context.VisitedFragments.Remove(fragmentName);
            fieldDepthTracker.EndFragment(fragmentName);
        }

        if (!fieldDepthTracker.AddFragment(fragmentName))
        {
            context.ReportMaxIntrospectionDepthOverflow(node);

            return Break;
        }

        return DefaultAction;
    }

    protected override ISyntaxVisitorAction Leave(
        FieldNode node,
        IDocumentValidatorContext context)
    {
        context.FieldDepth.Remove(context.OutputFields.Peek().Coordinate);
        context.Types.Pop();
        context.OutputFields.Pop();
        return Continue;
    }
}
