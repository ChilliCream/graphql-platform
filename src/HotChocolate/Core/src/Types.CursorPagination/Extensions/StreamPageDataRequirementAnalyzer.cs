using HotChocolate.Execution;
using HotChocolate.Execution.Processing;
using HotChocolate.Resolvers;

namespace HotChocolate.Types.Pagination;

internal static class StreamPageDataRequirementAnalyzer
{
    /// <summary>
    /// Gets the requirements of a connection field other than <c>pageInfo</c>.
    /// </summary>
    public static StreamPageDataRequirements GetConnectionRequirements(string fieldName)
        => fieldName switch
        {
            ConnectionType.Names.Edges or ConnectionType.Names.Nodes => StreamPageDataRequirements.AllRows,
            ConnectionType.Names.TotalCount => StreamPageDataRequirements.TotalCount,
            _ => StreamPageDataRequirements.None
        };

    /// <summary>
    /// Gets the requirements of a <c>pageInfo</c> field.
    /// </summary>
    public static StreamPageDataRequirements GetPageInfoRequirements(string fieldName)
        => fieldName switch
        {
            PageInfo.Names.HasPreviousPage or PageInfo.Names.StartCursor => StreamPageDataRequirements.FirstRow,
            PageInfo.Names.HasNextPage
                or PageInfo.Names.EndCursor
                or PageInfo.Names.ForwardCursors
                or PageInfo.Names.BackwardCursors => StreamPageDataRequirements.AllRows,
            _ => StreamPageDataRequirements.None
        };

    /// <summary>
    /// Gets the data the connection must hold in memory before its resolver returns, and the number of leading
    /// rows the streamed members deliver with the connection.
    /// </summary>
    public static StreamPageDataRequirements Analyze(IResolverContext context, out int initialRowCount)
    {
        initialRowCount = 0;
        var selection = context.Selection;

        if (selection.Type.NamedType() is not ObjectType connectionType)
        {
            return StreamPageDataRequirements.None;
        }

        if (selection.Features.TryGet<StreamPageDataRequirements>(out var precomputed))
        {
            return precomputed;
        }

        // The requirements of an unconditional selection are stored while its selection set is compiled.
        var selectionSet = selection.GetSelectionSet(connectionType);

        if (selection.Features.TryGet(out precomputed))
        {
            return precomputed;
        }

        var variables = context.Variables;
        var deferFlags = context.Operation.CreateDeferConditionFlags(variables);
        var connectionDeferUsage = selection.GetPrimaryDeferUsage(deferFlags);
        var plan = selectionSet.ExecutionGroupPlan;
        var honorsStreams = plan?.HonorsStreams(
            context.IncludeConditionFlags,
            deferFlags,
            connectionDeferUsage,
            variables) == true;
        var requirements = StreamPageDataRequirements.None;

        foreach (var child in context.GetSelections(connectionType))
        {
            if (child.GetPrimaryDeferUsage(deferFlags) != connectionDeferUsage)
            {
                continue;
            }

            if (honorsStreams
                && child.IsStreamable
                && child.StreamArguments is { } stream
                && plan!.TryGetNode(child.Id, out var node)
                && node.SlotIndex >= 0)
            {
                initialRowCount = Math.Max(initialRowCount, stream.GetInitialCount(variables));
                continue;
            }

            requirements |= child.Field.Name.Equals(ConnectionType.Names.PageInfo, StringComparison.Ordinal)
                ? AnalyzePageInfo(context, child, deferFlags, connectionDeferUsage)
                : GetConnectionRequirements(child.Field.Name);
        }

        return requirements;
    }

    private static StreamPageDataRequirements AnalyzePageInfo(
        IResolverContext context,
        Selection pageInfo,
        ConditionFlags deferFlags,
        DeferUsage? connectionDeferUsage)
    {
        if (pageInfo.Type.NamedType() is not ObjectType pageInfoType)
        {
            return StreamPageDataRequirements.None;
        }

        var requirements = StreamPageDataRequirements.None;

        foreach (var child in context.GetSelections(pageInfoType, pageInfo))
        {
            if (child.GetPrimaryDeferUsage(deferFlags) != connectionDeferUsage)
            {
                continue;
            }

            requirements |= GetPageInfoRequirements(child.Field.Name);
        }

        return requirements;
    }
}
