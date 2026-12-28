using System.Collections.Immutable;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Planning;

public sealed class SelectionSetIndex : ISelectionSetIndex
{
    private readonly ImmutableDictionary<SelectionSetNode, uint> _selectionSets;
    private readonly ImmutableDictionary<uint, SelectionSetNode> _selectionSetById;
    private readonly ImmutableDictionary<uint, uint> _clonedToOriginalMap;
    private readonly ImmutableDictionary<uint, ConcreteBranchScope> _concreteBranchScopes;
    private readonly ImmutableDictionary<ConcreteBranchScope, uint> _concreteBranchIds;
    private readonly uint _nextId;

    internal SelectionSetIndex(
        ImmutableDictionary<SelectionSetNode, uint> selectionSets,
        ImmutableDictionary<uint, SelectionSetNode> selectionSetById,
        ImmutableDictionary<uint, uint> clonedToOriginalMap,
        ImmutableDictionary<uint, ConcreteBranchScope> concreteBranchScopes,
        ImmutableDictionary<ConcreteBranchScope, uint> concreteBranchIds,
        uint nextId)
    {
        _selectionSets = selectionSets;
        _selectionSetById = selectionSetById;
        _clonedToOriginalMap = clonedToOriginalMap;
        _concreteBranchScopes = concreteBranchScopes;
        _concreteBranchIds = concreteBranchIds;
        _nextId = nextId;
    }

    internal uint NextId => _nextId;

    internal bool HasBranchScopes
        => !_clonedToOriginalMap.IsEmpty
            || !_concreteBranchScopes.IsEmpty
            || !_concreteBranchIds.IsEmpty;

    public uint GetId(SelectionSetNode selectionSet)
        => _selectionSets[selectionSet];

    public bool TryGetSelectionSet(uint id, out SelectionSetNode selectionSet)
        => _selectionSetById.TryGetValue(id, out selectionSet!);

    public bool TryGetOriginalIdFromCloned(uint clonedId, out uint originalId)
        => _clonedToOriginalMap.TryGetValue(clonedId, out originalId);

    public bool IsRegistered(SelectionSetNode selectionSet)
        => _selectionSets.ContainsKey(selectionSet);

    internal bool TryGetConcreteBranchId(
        uint parentSelectionSetId,
        string typeCondition,
        out uint branchSelectionSetId)
    {
        while (_clonedToOriginalMap.TryGetValue(
            parentSelectionSetId,
            out var originalSelectionSetId))
        {
            parentSelectionSetId = originalSelectionSetId;
        }

        return _concreteBranchIds.TryGetValue(
            new ConcreteBranchScope(parentSelectionSetId, typeCondition),
            out branchSelectionSetId);
    }

    public SelectionSetIndexBuilder ToBuilder()
        => new(
            _selectionSets,
            _selectionSetById,
            _clonedToOriginalMap,
            _concreteBranchScopes,
            _concreteBranchIds,
            _nextId);
}

internal static class SelectionSetIndexExtensions
{
    internal static bool TryGetConcreteBranchId(
        this ISelectionSetIndex index,
        uint parentSelectionSetId,
        string typeCondition,
        out uint branchSelectionSetId)
    {
        switch (index)
        {
            case SelectionSetIndex concreteIndex:
                return concreteIndex.TryGetConcreteBranchId(
                    parentSelectionSetId,
                    typeCondition,
                    out branchSelectionSetId);

            case SelectionSetIndexBuilder builder:
                return builder.TryGetConcreteBranchId(
                    parentSelectionSetId,
                    typeCondition,
                    out branchSelectionSetId);

            default:
                branchSelectionSetId = 0;
                return false;
        }
    }
}

internal readonly record struct ConcreteBranchScope(
    uint ParentSelectionSetId,
    string TypeCondition);
