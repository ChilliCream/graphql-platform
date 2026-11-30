using HotChocolate.Language;
using HotChocolate.Language.Visitors;

namespace HotChocolate.Validation.Rules;

/// <summary>
/// A visitor that limits how often field coordinates repeat along a path,
/// counting what a fragment adds at each of its spreads.
/// </summary>
internal abstract class FieldCycleDepthVisitor : TypeDocumentValidatorVisitor
{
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
            ReportOverflow(context, node);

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

    /// <summary>
    /// Reports that a field coordinate exceeded its cycle depth limit at a node.
    /// </summary>
    /// <param name="context">
    /// The validation context.
    /// </param>
    /// <param name="node">
    /// The field or fragment spread at which the limit was exceeded.
    /// </param>
    protected abstract void ReportOverflow(IDocumentValidatorContext context, ISyntaxNode node);
}
