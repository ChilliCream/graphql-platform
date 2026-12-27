using System.Text.Json;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Text.Json;

namespace HotChocolate.Fusion.Execution.Results;

/// <summary>
/// Collects the targets of a lookup that got no variable set because a value they require is missing,
/// or because a type condition of a requirement does not match.
/// </summary>
internal struct WithheldTargets
{
    private List<CompositeResultElement>? _typeNotApplicableTargets;

    /// <summary>
    /// Gets the paths of the targets that miss a required value, or <c>null</c> when there is none.
    /// </summary>
    public HashSet<CompactPath>? MissingPaths { get; private set; }

    /// <summary>
    /// Records <paramref name="target"/> when <paramref name="mapResult"/> is missing or not applicable
    /// because of a type condition.
    /// </summary>
    public void Add(RequirementMapResult mapResult, CompositeResultElement target)
    {
        if (mapResult is RequirementMapResult.Missing)
        {
            (MissingPaths ??= []).Add(target.CompactPath);
        }
        else if (mapResult is RequirementMapResult.TypeNotApplicable)
        {
            (_typeNotApplicableTargets ??= []).Add(target);
        }
    }

    /// <summary>
    /// Marks the fields of <paramref name="resultSelectionSet"/> that the targets not applicable because of
    /// a type condition have no value for.
    /// </summary>
    public readonly void MarkTypeWithheldFields(ResultSelectionSet? resultSelectionSet)
    {
        if (_typeNotApplicableTargets is null || resultSelectionSet is null)
        {
            return;
        }

        foreach (var target in _typeNotApplicableTargets)
        {
            foreach (var responseName in resultSelectionSet.ResponseNames)
            {
                if (target.TryGetProperty(responseName, out var field)
                    && field.ValueKind is JsonValueKind.Undefined)
                {
                    field.MarkTypeWithheld();
                }
            }
        }
    }
}
