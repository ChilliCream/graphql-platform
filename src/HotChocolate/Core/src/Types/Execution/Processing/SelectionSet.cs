using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using HotChocolate.Types;

namespace HotChocolate.Execution.Processing;

/// <summary>
/// A selection set is primarily composed of field selections.
/// When needed a selection set can preserve fragments so that the execution engine
/// can branch the processing of these fragments.
/// </summary>
public sealed class SelectionSet : ISelectionSet
{
    private readonly Selection[] _selections;
    private readonly FrozenDictionary<string, Selection> _responseNameLookup;
    private readonly SelectionLookup _utf8ResponseNameLookup;
    private Flags _flags;
    private Operation? _declaringOperation;
    private ExecutionGroupPlan? _executionGroupPlan;

    internal SelectionSet(
        int id,
        SelectionPath path,
        IObjectTypeDefinition type,
        Selection[] selections,
        bool isConditional,
        bool hasDeferredSelections = false)
    {
        ArgumentNullException.ThrowIfNull(selections);

        Id = id;
        Path = path;
        Type = type;
        _flags = isConditional ? Flags.Conditional : Flags.None;

        if (hasDeferredSelections)
        {
            _flags |= Flags.HasDeferredSelections;
        }

        _selections = selections;
        DeferUsageSetCount = hasDeferredSelections ? CountDeferUsageSets(selections) : 0;
        _responseNameLookup = _selections.ToFrozenDictionary(t => t.ResponseName);
        _utf8ResponseNameLookup = SelectionLookup.Create(this);
    }

    /// <summary>
    /// Gets an operation unique selection-set identifier of this selection.
    /// </summary>
    public int Id { get; }

    /// <summary>
    /// Gets the path where this selection set is located within the GraphQL operation document.
    /// </summary>
    public SelectionPath Path { get; }

    /// <summary>
    /// Defines if this list needs post-processing for skip and include.
    /// </summary>
    public bool IsConditional => (_flags & Flags.Conditional) == Flags.Conditional;

    /// <inheritdoc />
    public bool HasIncrementalParts => (_flags & Flags.HasDeferredSelections) == Flags.HasDeferredSelections;

    /// <summary>
    /// Gets the number of distinct defer usage sets among the selections of this selection set.
    /// Selections that are not deferred do not count.
    /// </summary>
    internal int DeferUsageSetCount { get; }

    /// <summary>
    /// Gets the type context of this selection set.
    /// </summary>
    public IObjectTypeDefinition Type { get; }

    IComplexTypeDefinition ISelectionSet.Type => Type;

    /// <summary>
    /// Gets the declaring operation.
    /// </summary>
    public Operation DeclaringOperation => _declaringOperation ?? throw ThrowHelper.SelectionSet_NotFullyInitialized();

    IOperation ISelectionSet.DeclaringOperation => DeclaringOperation;

    /// <summary>
    /// Gets the selections that shall be executed.
    /// </summary>
    public ReadOnlySpan<Selection> Selections => _selections;

    IEnumerable<ISelection> ISelectionSet.GetSelections() => _selections;

    /// <summary>
    /// Tries to resolve a selection by name.
    /// </summary>
    /// <param name="responseName">
    /// The selection response name.
    /// </param>
    /// <param name="selection">
    /// The resolved selection.
    /// </param>
    /// <returns>
    /// Returns true if the selection was successfully resolved.
    /// </returns>
    public bool TryGetSelection(string responseName, [NotNullWhen(true)] out Selection? selection)
        => _responseNameLookup.TryGetValue(responseName, out selection);

    /// <summary>
    /// Tries to resolve a selection by name.
    /// </summary>
    /// <param name="utf8ResponseName">
    /// The selection response name.
    /// </param>
    /// <param name="selection">
    /// The resolved selection.
    /// </param>
    /// <returns>
    /// Returns true if the selection was successfully resolved.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetSelection(ReadOnlySpan<byte> utf8ResponseName, [NotNullWhen(true)] out Selection? selection)
    {
        // Many execution selection sets are tiny (1-4 fields), so direct
        // span comparisons avoid hash computation/probing in the hot path.
        var selections = _selections;

        switch (selections.Length)
        {
            case 1:
                var candidate = selections[0];

                if (utf8ResponseName.SequenceEqual(candidate.Utf8ResponseName))
                {
                    selection = candidate;
                    return true;
                }

                selection = default;
                return false;

            case 2:
                var candidate0 = selections[0];

                if (utf8ResponseName.SequenceEqual(candidate0.Utf8ResponseName))
                {
                    selection = candidate0;
                    return true;
                }

                var candidate1 = selections[1];

                if (utf8ResponseName.SequenceEqual(candidate1.Utf8ResponseName))
                {
                    selection = candidate1;
                    return true;
                }

                selection = default;
                return false;

            case 3:
                var firstCandidate = selections[0];

                if (utf8ResponseName.SequenceEqual(firstCandidate.Utf8ResponseName))
                {
                    selection = firstCandidate;
                    return true;
                }

                var secondCandidate = selections[1];

                if (utf8ResponseName.SequenceEqual(secondCandidate.Utf8ResponseName))
                {
                    selection = secondCandidate;
                    return true;
                }

                var thirdCandidate = selections[2];

                if (utf8ResponseName.SequenceEqual(thirdCandidate.Utf8ResponseName))
                {
                    selection = thirdCandidate;
                    return true;
                }

                selection = default;
                return false;

            case 4:
                var firstCandidate4 = selections[0];

                if (utf8ResponseName.SequenceEqual(firstCandidate4.Utf8ResponseName))
                {
                    selection = firstCandidate4;
                    return true;
                }

                var secondCandidate4 = selections[1];

                if (utf8ResponseName.SequenceEqual(secondCandidate4.Utf8ResponseName))
                {
                    selection = secondCandidate4;
                    return true;
                }

                var thirdCandidate4 = selections[2];

                if (utf8ResponseName.SequenceEqual(thirdCandidate4.Utf8ResponseName))
                {
                    selection = thirdCandidate4;
                    return true;
                }

                var fourthCandidate4 = selections[3];

                if (utf8ResponseName.SequenceEqual(fourthCandidate4.Utf8ResponseName))
                {
                    selection = fourthCandidate4;
                    return true;
                }

                selection = default;
                return false;

        }

        if (selections.Length <= 7)
        {
            return TryGetSelectionLinear(utf8ResponseName, selections, out selection);
        }

        return _utf8ResponseNameLookup.TryGetSelection(utf8ResponseName, out selection);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryGetSelectionLinear(
        ReadOnlySpan<byte> utf8ResponseName,
        Selection[] selections,
        [NotNullWhen(true)] out Selection? selection)
    {
        for (var i = 0; i < selections.Length; i++)
        {
            var candidate = selections[i];

            if (utf8ResponseName.SequenceEqual(candidate.Utf8ResponseName))
            {
                selection = candidate;
                return true;
            }
        }

        selection = default;
        return false;
    }

    /// <summary>
    /// Gets the execution group resolved against this selection set, or <c>null</c> if the selection set
    /// does not belong to the result of a group root field.
    /// </summary>
    internal ExecutionGroupPlan? ExecutionGroupPlan => _executionGroupPlan;

    internal void Complete(Operation declaringOperation, ExecutionGroup? executionGroup)
    {
        if ((_flags & Flags.Sealed) == Flags.Sealed)
        {
            throw new InvalidOperationException("Selection set is already sealed.");
        }

        _declaringOperation = declaringOperation;

        foreach (var selection in _selections)
        {
            selection.Complete(this);
        }

        if (executionGroup is not null)
        {
            _executionGroupPlan = ExecutionGroupPlan.Create(declaringOperation, this, executionGroup);
        }

        _flags |= Flags.Sealed;
    }

    private static int CountDeferUsageSets(Selection[] selections)
    {
        var count = 0;

        for (var i = 0; i < selections.Length; i++)
        {
            var set = selections[i].DeferUsageSet;

            if (set is null)
            {
                continue;
            }

            var isNew = true;

            for (var j = 0; j < i; j++)
            {
                if (ReferenceEquals(selections[j].DeferUsageSet, set))
                {
                    isNew = false;
                    break;
                }
            }

            if (isNew)
            {
                count++;
            }
        }

        return count;
    }

    [Flags]
    private enum Flags
    {
        None = 0,
        Conditional = 1,
        Sealed = 2,
        HasDeferredSelections = 4
    }

    public override string ToString()
    {
        // this produces the rough structure of the selection set for debugging purposes.
        var sb = new StringBuilder();

        foreach (var selection in _selections)
        {
            if (selection.Type.IsLeafType())
            {
                if (selection.ResponseName.Equals(selection.Field.Name))
                {
                    sb.AppendLine(selection.ResponseName);
                }
                else
                {
                    sb.AppendLine($"{selection.ResponseName}: {selection.Field.Name}");
                }
            }
            else
            {
                if (selection.ResponseName.Equals(selection.Field.Name))
                {
                    sb.AppendLine($"{selection.ResponseName} {{ ... }}");
                }
                else
                {
                    sb.AppendLine($"{selection.ResponseName}: {selection.Field.Name} {{{{ ... }}}}");
                }
            }
        }

        return sb.ToString();
    }
}
