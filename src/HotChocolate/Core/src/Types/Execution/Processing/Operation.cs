using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HotChocolate.Features;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Execution.Processing;

public sealed class Operation : IOperation
{
    private static long s_nextCacheId;

#if NET9_0_OR_GREATER
    private readonly Lock _sync = new();
#else
    private readonly object _sync = new();
#endif

    private readonly ConcurrentDictionary<(int, string), SelectionSet> _selectionSets = [];
    private readonly OperationCompiler _compiler;
    private readonly IncludeConditionCollection _includeConditions;
    private readonly DeferConditionCollection _deferConditions;
    private readonly DeferUsageRegistry? _deferUsageRegistry;
    private readonly OperationFeatureCollection _features;
    private object[] _elementsById;
    private int _lastId;

    internal Operation(
        string id,
        string hash,
        DocumentNode document,
        OperationDefinitionNode definition,
        ObjectType rootType,
        Schema schema,
        SelectionSet rootSelectionSet,
        OperationCompiler compiler,
        IncludeConditionCollection includeConditions,
        DeferConditionCollection deferConditions,
        DeferUsageRegistry? deferUsageRegistry,
        OperationFeatureCollection features,
        int lastId,
        object[] elementsById,
        bool hasIncrementalParts)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(rootType);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(rootSelectionSet);
        ArgumentNullException.ThrowIfNull(compiler);
        ArgumentNullException.ThrowIfNull(includeConditions);
        ArgumentNullException.ThrowIfNull(deferConditions);
        ArgumentNullException.ThrowIfNull(elementsById);

        Id = id;
        Hash = hash;
        Document = document;
        Definition = definition;
        RootType = rootType;
        Schema = schema;
        RootSelectionSet = rootSelectionSet;
        _compiler = compiler;
        _includeConditions = includeConditions;
        _deferConditions = deferConditions;
        _deferUsageRegistry = deferUsageRegistry;
        _lastId = lastId;
        _elementsById = elementsById;
        _features = features;
        HasIncrementalParts = hasIncrementalParts;
        HasWideIncludeFlags = includeConditions.Count > 64;
        HasWideDeferFlags = deferConditions.Count > 64;
        CacheId = CreateCacheId();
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
    /// Gets the name of the operation.
    /// </summary>
    public string? Name => Definition.Name?.Value;

    /// <summary>
    /// Gets the normalized operation document.
    /// </summary>
    public DocumentNode Document { get; }

    /// <summary>
    /// Gets the syntax node representing the operation definition.
    /// </summary>
    public OperationDefinitionNode Definition { get; }

    /// <summary>
    /// Gets the root type on which the operation is executed.
    /// </summary>
    public ObjectType RootType { get; }

    IObjectTypeDefinition IOperation.RootType => RootType;

    public OperationType Kind => Definition.Operation;

    /// <summary>
    /// Gets the schema for which this operation is compiled.
    /// </summary>
    public Schema Schema { get; }

    ISchemaDefinition IOperation.Schema => Schema;

    /// <summary>
    /// Gets the prepared root selections for this operation.
    /// </summary>
    /// <returns>
    /// Returns the prepared root selections for this operation.
    /// </returns>
    public SelectionSet RootSelectionSet { get; }

    ISelectionSet IOperation.RootSelectionSet
        => RootSelectionSet;

    /// <inheritdoc cref="IFeatureProvider"/>
    public OperationFeatureCollection Features => _features;

    IFeatureCollection IFeatureProvider.Features => Features;

    /// <inheritdoc />
    public bool HasIncrementalParts { get; }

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
    /// Gets a snapshot of the defer usage sets compiled so far, ordered by <see cref="DeferUsageSet.Index"/>.
    /// </summary>
    internal ImmutableArray<DeferUsageSet> DeferUsageSets => _deferUsageRegistry?.Sets ?? [];

    /// <summary>
    /// Gets the defer usages and defer usage sets of this operation.
    /// </summary>
    internal DeferUsageRegistry? DeferUsageRegistry => _deferUsageRegistry;

    /// <summary>
    /// Gets the process-unique cache identifier for this operation.
    /// </summary>
    internal long CacheId { get; }

    private static long CreateCacheId() => Interlocked.Increment(ref s_nextCacheId);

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
    public SelectionSet GetSelectionSet(Selection selection, IObjectTypeDefinition typeContext)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(typeContext);

        if (typeContext is not ObjectType objectType)
        {
            throw new ArgumentException(
                "typeContext is not an ObjectType object.",
                nameof(typeContext));
        }

        var key = (selection.Id, typeContext.Name);

        if (!_selectionSets.TryGetValue(key, out var selectionSet))
        {
            lock (_sync)
            {
                if (!_selectionSets.TryGetValue(key, out selectionSet))
                {
                    selectionSet =
                        _compiler.CompileSelectionSet(
                            this,
                            selection,
                            objectType,
                            _includeConditions,
                            _deferConditions,
                            ref _elementsById,
                            ref _lastId);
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
            if (includeCondition.IsIncluded(variables))
            {
                includeFlags |= 1ul << index;
            }

            index++;

            // Conditions with index >= 64 live in the overflow words created by
            // CreateIncludeFlagsOverflow; setting their bits here would wrap.
            if (index == 64)
            {
                break;
            }
        }

        return includeFlags;
    }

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

            // Conditions with index >= 64 live in the overflow words created by
            // CreateDeferFlagsOverflow; setting their bits here would wrap.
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
    {
        var overflow = HasWideIncludeFlags
            ? new ulong[(_includeConditions.Count - 1) >> 6]
            : null;
        var index = 0;
        var word0 = 0ul;

        foreach (var includeCondition in _includeConditions)
        {
            if (includeCondition.IsIncluded(variables))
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

    internal Selection GetSelectionById(int id)
        => Unsafe.As<Selection>(Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_elementsById), id));

    internal SelectionSet GetSelectionSetById(int id)
        => Unsafe.As<SelectionSet>(Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_elementsById), id));

    public override string ToString() => OperationPrinter.Print(this);
}
