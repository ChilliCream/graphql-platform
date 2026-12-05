using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HotChocolate.Execution;
using HotChocolate.Features;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Execution.Nodes;

public sealed class Operation : IOperation
{
#if NET9_0_OR_GREATER
    private readonly Lock _sync = new();
#else
    private readonly object _sync = new();
#endif
    private readonly ConcurrentDictionary<(int, string), SelectionSet> _selectionSets = [];
    private readonly OperationCompiler _compiler;
    private readonly IncludeConditionCollection _includeConditions;
    private readonly DeferConditionCollection _deferConditions;
    private readonly IReadOnlyDictionary<InlineFragmentNode, DeliveryGroup> _deliveryGroupByFragment;
    private readonly OperationFeatureCollection _features;
    private readonly bool _hasIncrementalParts;
    private object[] _elementsById;
    private int _lastId;

    internal Operation(
        string id,
        string hash,
        string shortHash,
        OperationDefinitionNode definition,
        IObjectTypeDefinition rootType,
        ISchemaDefinition schema,
        SelectionSet rootSelectionSet,
        OperationCompiler compiler,
        IncludeConditionCollection includeConditions,
        DeferConditionCollection deferConditions,
        IReadOnlyDictionary<InlineFragmentNode, DeliveryGroup> deliveryGroupByFragment,
        bool hasIncrementalParts,
        int lastId,
        object[] elementsById)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);
        ArgumentException.ThrowIfNullOrWhiteSpace(shortHash);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(rootType);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(rootSelectionSet);
        ArgumentNullException.ThrowIfNull(compiler);
        ArgumentNullException.ThrowIfNull(includeConditions);
        ArgumentNullException.ThrowIfNull(deferConditions);
        ArgumentNullException.ThrowIfNull(deliveryGroupByFragment);
        ArgumentNullException.ThrowIfNull(elementsById);

        Id = id;
        Hash = hash;
        ShortHash = shortHash;
        Definition = definition;
        RootType = rootType;
        Schema = schema;
        RootSelectionSet = rootSelectionSet;
        _compiler = compiler;
        _includeConditions = includeConditions;
        _deferConditions = deferConditions;
        _deliveryGroupByFragment = deliveryGroupByFragment;
        _hasIncrementalParts = hasIncrementalParts;
        _lastId = lastId;
        _elementsById = elementsById;
        HasWideIncludeFlags = includeConditions.Count > 64;
        HasWideDeferFlags = deferConditions.Count > 64;

        _features = new OperationFeatureCollection();
        rootSelectionSet.Seal(this);
    }

    /// <summary>
    /// Gets the internal unique identifier for this operation.
    /// </summary>
    public string Id { get; }

    /// <summary>
    /// Gets the hash of the original operation document.
    /// </summary>
    public string Hash { get; }

    /// <summary>
    /// Gets the short hash of the original operation document.
    /// </summary>
    public string ShortHash { get; }

    /// <summary>
    /// Gets the name of the operation.
    /// </summary>
    public string? Name => Definition.Name?.Value;

    /// <summary>
    /// Gets the syntax node representing the operation definition.
    /// </summary>
    public OperationDefinitionNode Definition { get; }

    /// <summary>
    /// Gets the root type on which the operation is executed.
    /// </summary>
    public IObjectTypeDefinition RootType { get; }

    /// <summary>
    /// Gets the schema for which this operation is compiled.
    /// </summary>
    public ISchemaDefinition Schema { get; }

    /// <summary>
    /// Gets the prepared root selections for this operation.
    /// </summary>
    /// <returns>
    /// Returns the prepared root selections for this operation.
    /// </returns>
    public SelectionSet RootSelectionSet { get; }

    internal IncludeCondition GetIncludeCondition(int index) => _includeConditions[index];

    ISelectionSet IOperation.RootSelectionSet
        => RootSelectionSet;

    /// <inheritdoc cref="IFeatureProvider"/>
    public IFeatureCollection Features => _features;

    public bool HasIncrementalParts => _hasIncrementalParts;

    /// <summary>
    /// Gets a value indicating whether this operation has more than 64 include
    /// conditions and therefore requires the wide include flag overloads.
    /// </summary>
    public bool HasWideIncludeFlags { get; }

    /// <summary>
    /// Gets a value indicating whether this operation has more than 64 defer
    /// conditions and therefore requires the wide defer flag overloads.
    /// </summary>
    public bool HasWideDeferFlags { get; }

    /// <summary>
    /// Gets the number of distinct include conditions of this operation.
    /// </summary>
    internal int IncludeConditionCount => _includeConditions.Count;

    /// <summary>
    /// Gets the number of distinct defer conditions of this operation.
    /// </summary>
    internal int DeferConditionCount => _deferConditions.Count;

    /// <summary>
    /// Gets the selection set for the specified <paramref name="selection"/>
    /// if the selections named return type is an object type.
    /// </summary>
    /// <param name="selection">
    /// The selection set for which the selection set shall be resolved.
    /// </param>
    /// <returns>
    /// Returns the selection set for the specified <paramref name="selection"/> and
    /// the named return type of the selection.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// - The specified <paramref name="selection"/> has no selection set.
    /// - The specified <paramref name="selection"/> returns an abstract named type.
    /// </exception>
    public SelectionSet GetSelectionSet(Selection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        var typeContext = selection.Field.Type.NamedType<IObjectTypeDefinition>();
        return GetSelectionSet(selection, typeContext);
    }

    /// <summary>
    /// Gets the selection set for the specified <paramref name="selection"/> and
    /// <paramref name="typeContext"/>.
    /// </summary>
    /// <param name="selection">
    /// The selection set for which the selection set shall be resolved.
    /// </param>
    /// <param name="typeContext">
    /// The result type context.
    /// </param>
    /// <returns>
    /// Returns the selection set for the specified <paramref name="selection"/> and
    /// <paramref name="typeContext"/>.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The specified <paramref name="selection"/> has no selection set.
    /// </exception>
    public SelectionSet GetSelectionSet(Selection selection, IComplexTypeDefinition typeContext)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(typeContext);
        Debug.Assert(typeContext is FusionComplexTypeDefinition);

        var key = (selection.Id, typeContext.Name);

        if (!_selectionSets.TryGetValue(key, out var selectionSet))
        {
            lock (_sync)
            {
                if (!_selectionSets.TryGetValue(key, out selectionSet))
                {
                    selectionSet =
                        _compiler.CompileSelectionSet(
                            selection,
                            (FusionComplexTypeDefinition)typeContext,
                            _includeConditions,
                            _deliveryGroupByFragment,
                            HasWideIncludeFlags,
                            HasWideDeferFlags,
                            ref _elementsById,
                            ref _lastId);
                    selectionSet.Seal(this);
                    _selectionSets.TryAdd(key, selectionSet);
                }
            }
        }

        return selectionSet;
    }

    ISelectionSet IOperation.GetSelectionSet(ISelection selection, IObjectTypeDefinition typeContext)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(typeContext);

        if (selection is not Selection internalSelection)
        {
            throw new InvalidOperationException(
                $"Only selections of the type {typeof(Selection).FullName} are supported.");
        }

        return GetSelectionSet(internalSelection, typeContext);
    }

    /// <summary>
    /// Gets the possible return types for the <paramref name="selection"/>.
    /// </summary>
    /// <param name="selection">
    /// The selection for which the possible result types shall be returned.
    /// </param>
    /// <returns>
    /// Returns the possible return types for the specified <paramref name="selection"/>.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The specified <paramref name="selection"/> has no selection set.
    /// </exception>
    public IEnumerable<IObjectTypeDefinition> GetPossibleTypes(Selection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);

        return Schema.GetPossibleTypes(selection.Field.Type.NamedType());
    }

    IEnumerable<IObjectTypeDefinition> IOperation.GetPossibleTypes(ISelection selection)
        => Schema.GetPossibleTypes(selection.Field.Type.NamedType());

    /// <summary>
    /// Creates the include flags for the specified variable values.
    /// </summary>
    /// <param name="variables">
    /// The variable values.
    /// </param>
    /// <returns>
    /// Returns the include flags for the specified variable values.
    /// </returns>
    public ulong CreateIncludeFlags(IVariableValueCollection variables)
    {
        var index = 0;
        var includeFlags = 0ul;

        foreach (var includeCondition in _includeConditions)
        {
            if (includeCondition.Evaluate(variables, out _) is ConditionState.Included)
            {
                includeFlags |= 1ul << index;
            }

            index++;

            // The single-word API only evaluates the first 64 conditions.
            if (index == 64)
            {
                break;
            }
        }

        return includeFlags;
    }

    /// <summary>
    /// Creates the defer flags for the specified variable values.
    /// </summary>
    /// <param name="variables">
    /// The variable values.
    /// </param>
    /// <returns>
    /// Returns the defer flags for the specified variable values.
    /// </returns>
    public ulong CreateDeferFlags(IVariableValueCollection variables)
    {
        var index = 0;
        var deferFlags = 0ul;

        foreach (var deferCondition in _deferConditions)
        {
            if (deferCondition.IsDeferred(variables))
            {
                deferFlags |= 1ul << index;
            }

            index++;

            // The single-word API only evaluates the first 64 conditions.
            if (index == 64)
            {
                break;
            }
        }

        return deferFlags;
    }

    /// <summary>
    /// Creates the include condition flags for the specified variable values.
    /// </summary>
    public ConditionFlags CreateIncludeConditionFlags(IVariableValueCollection variables)
        => CreateIncludeConditionFlags(variables, out _, out _);

    internal ConditionFlags CreateIncludeConditionFlags(
        IVariableValueCollection variables,
        out ConditionFlags invalidFlags,
        out bool hasNullConditionVariables)
    {
        hasNullConditionVariables = false;
        var overflow = HasWideIncludeFlags
            ? new ulong[(_includeConditions.Count - 1) >> 6]
            : null;
        var index = 0;
        var word0 = 0ul;

        var invalidWord0 = 0ul;
        ulong[]? invalidOverflow = null;

        foreach (var includeCondition in _includeConditions)
        {
            var state = includeCondition.Evaluate(variables, out var hasNullVariable);
            hasNullConditionVariables |= hasNullVariable;
            if (state is ConditionState.Included)
            {
                if (index < 64)
                {
                    word0 |= 1ul << index;
                }
                else
                {
                    overflow![(index >> 6) - 1] |= 1ul << (index & 63);
                }
            }
            else if (state is ConditionState.Invalid)
            {
                if (index < 64)
                {
                    invalidWord0 |= 1ul << index;
                }
                else
                {
                    invalidOverflow ??= new ulong[overflow!.Length];
                    invalidOverflow[(index >> 6) - 1] |= 1ul << (index & 63);
                }
            }

            index++;
        }

        invalidFlags = new ConditionFlags(invalidWord0, invalidOverflow);
        return new ConditionFlags(word0, overflow);
    }

    /// <summary>
    /// Creates the defer condition flags for the specified variable values.
    /// </summary>
    public ConditionFlags CreateDeferConditionFlags(IVariableValueCollection variables)
    {
        var overflow = HasWideDeferFlags
            ? new ulong[(_deferConditions.Count - 1) >> 6]
            : null;
        var index = 0;
        var word0 = 0ul;

        foreach (var deferCondition in _deferConditions)
        {
            if (deferCondition.IsDeferred(variables))
            {
                if (index < 64)
                {
                    word0 |= 1ul << index;
                }
                else
                {
                    overflow![(index >> 6) - 1] |= 1ul << (index & 63);
                }
            }

            index++;
        }

        return new ConditionFlags(word0, overflow);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Selection GetSelectionById(int id)
        => Unsafe.As<Selection>(Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_elementsById), id));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal SelectionSet GetSelectionSetById(int id)
        => Unsafe.As<SelectionSet>(Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_elementsById), id));
}
