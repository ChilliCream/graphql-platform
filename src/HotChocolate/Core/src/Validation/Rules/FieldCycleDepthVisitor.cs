using HotChocolate.Features;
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
        DocumentValidatorContext context)
    {
        var fieldDepthTracker = GetFieldDepthTracker(context);
        var fragmentName = node.Name.Value;

        if (!fieldDepthTracker.IsFragmentMeasured(fragmentName))
        {
            if (!context.Fragments.TryEnter(node, out var fragment))
            {
                if (context.Fragments.IsRefusedByVisitLimit(node))
                {
                    context.ReportMaxFragmentVisitsOverflow(node);

                    return Break;
                }

                return DefaultAction;
            }

            fieldDepthTracker.BeginFragment();

            if (Visit(fragment, node, context).IsBreak())
            {
                return Break;
            }

            context.Fragments.Leave(fragment);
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
        DocumentValidatorContext context)
    {
        GetFieldDepthTracker(context).Remove(context.OutputFields.Peek().Coordinate);
        context.Types.Pop();
        context.OutputFields.Pop();

        return Continue;
    }

    /// <summary>
    /// Gets the field depth tracker of the current validation.
    /// </summary>
    /// <param name="context">
    /// The validation context.
    /// </param>
    /// <returns>
    /// The field depth tracker.
    /// </returns>
    protected static FieldDepthCycleTracker GetFieldDepthTracker(DocumentValidatorContext context)
        => context.Features.GetRequired<FieldDepthCycleTracker>();

    /// <summary>
    /// Reports that a field coordinate exceeded its cycle depth limit at a node.
    /// </summary>
    /// <param name="context">
    /// The validation context.
    /// </param>
    /// <param name="node">
    /// The field or fragment spread at which the limit was exceeded.
    /// </param>
    protected abstract void ReportOverflow(DocumentValidatorContext context, ISyntaxNode node);
}
