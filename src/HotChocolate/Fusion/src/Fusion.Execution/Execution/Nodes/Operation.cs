using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HotChocolate.Execution;
using HotChocolate.Features;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Language.Visitors;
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
    private Dictionary<string, bool>? _excludingConditionValues;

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
            if (includeCondition.IsIncluded(variables))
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
    /// Creates the include condition flags for the specified variable values. A condition whose
    /// variable holds an explicit null is not included and is set in
    /// <paramref name="invalidConditions"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal ConditionFlags CreateIncludeConditionFlags(
        IVariableValueCollection variables,
        out ConditionFlags invalidConditions)
    {
        try
        {
            invalidConditions = default;
            return CreateIncludeConditionFlags(variables);
        }
        catch (InvalidOperationException) when (HasNullConditionVariable(variables))
        {
            return CreateIncludeConditionFlagsWithNullConditions(variables, out invalidConditions);
        }
    }

    /// <summary>
    /// Gets whether the variable of any include condition holds an explicit null
    /// in <paramref name="variables"/>.
    /// </summary>
    internal bool HasNullConditionVariable(IVariableValueCollection variables)
    {
        foreach (var includeCondition in _includeConditions)
        {
            if (HasNullVariable(includeCondition, variables))
            {
                return true;
            }
        }

        return false;
    }

    private ConditionFlags CreateIncludeConditionFlagsWithNullConditions(
        IVariableValueCollection variables,
        out ConditionFlags invalidConditions)
    {
        var overflow = HasWideIncludeFlags
            ? new ulong[(_includeConditions.Count - 1) >> 6]
            : null;
        var index = 0;
        var word0 = 0ul;
        var invalid = default(PathIncludeFlagsBuilder);

        foreach (var includeCondition in _includeConditions)
        {
            if (IsIncluded(includeCondition, variables, out var isInvalid))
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

            if (isInvalid)
            {
                invalid = invalid.Add(index);
            }

            index++;
        }

        invalidConditions = new ConditionFlags(invalid.Word0, invalid.Overflow);
        return new ConditionFlags(word0, overflow);
    }

    // @skip is evaluated before @include, so a @skip that is true excludes the selection
    // without reading the @include variable.
    private static bool IsIncluded(
        IncludeCondition condition,
        IVariableValueCollection variables,
        out bool isInvalid)
    {
        isInvalid = false;

        if (condition.Skip is { } skip)
        {
            if (variables.TryGetValue<NullValueNode>(skip, out _))
            {
                isInvalid = true;
                return false;
            }

            if (variables.TryGetValue<BooleanValueNode>(skip, out var skipValue) && skipValue.Value)
            {
                return false;
            }
        }

        if (condition.Include is { } include && variables.TryGetValue<NullValueNode>(include, out _))
        {
            isInvalid = true;
            return false;
        }

        return condition.IsIncluded(variables);
    }

    private static bool HasNullVariable(IncludeCondition condition, IVariableValueCollection variables)
        => (condition.Skip is { } skip && variables.TryGetValue<NullValueNode>(skip, out _))
            || (condition.Include is { } include && variables.TryGetValue<NullValueNode>(include, out _));

    /// <summary>
    /// Gets the index of the first invalid condition that a selection of
    /// <paramref name="selectionSet"/> carries, or -1 if there is none. A selection whose other
    /// path conditions are not all included is never evaluated and does not count.
    /// </summary>
    internal int GetInvalidConditionIndex(
        SelectionSet selectionSet,
        ConditionFlags includeConditions,
        ConditionFlags invalidConditions)
    {
        for (var index = 0; index < _includeConditions.Count; index++)
        {
            if (!IsSet(invalidConditions, index))
            {
                continue;
            }

            foreach (var selection in selectionSet.Selections)
            {
                foreach (var syntaxNode in selection.SyntaxNodes)
                {
                    if (IsSet(syntaxNode.PathConditionFlags, index)
                        && AreOthersIncluded(syntaxNode.PathConditionFlags, includeConditions, invalidConditions))
                    {
                        return index;
                    }
                }
            }
        }

        return -1;

        static bool AreOthersIncluded(ConditionFlags path, ConditionFlags included, ConditionFlags invalid)
        {
            if ((path.Word0 & ~invalid.Word0 & ~included.Word0) != 0)
            {
                return false;
            }

            if (path.Overflow is { } overflow)
            {
                for (var i = 0; i < overflow.Length; i++)
                {
                    if ((overflow[i] & ~Word(invalid.Overflow, i) & ~Word(included.Overflow, i)) != 0)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        static ulong Word(ulong[]? words, int index)
            => words is not null && index < words.Length ? words[index] : 0;

        static bool IsSet(ConditionFlags flags, int index)
            => index < 64
                ? (flags.Word0 & (1ul << index)) != 0
                : flags.Overflow is { } overflow
                    && (index >> 6) - 1 < overflow.Length
                    && (overflow[(index >> 6) - 1] & (1ul << (index & 63))) != 0;
    }

    /// <summary>
    /// Gets the directive name and the variable name of the include condition at
    /// <paramref name="index"/> whose variable holds an explicit null in
    /// <paramref name="variables"/>.
    /// </summary>
    internal (string Directive, string Variable) GetNullConditionVariable(
        int index,
        IVariableValueCollection variables)
    {
        var condition = _includeConditions[index];

        return condition.Skip is { } skip && variables.TryGetValue<NullValueNode>(skip, out _)
            ? (DirectiveNames.Skip.Name, skip)
            : (DirectiveNames.Include.Name, condition.Include!);
    }

    /// <summary>
    /// Replaces every explicit null of a variable that the operation uses only as the condition
    /// of <c>@include</c> or only as the condition of <c>@skip</c> with the value that excludes
    /// the selection.
    /// </summary>
    internal IVariableValueCollection ReplaceNullConditionVariables(IVariableValueCollection variables)
    {
        var excludingValues = _excludingConditionValues ??= CollectExcludingConditionValues();
        var values = new Dictionary<string, VariableValue>();

        foreach (var variable in variables)
        {
            values[variable.Name] = variable.Value is NullValueNode
                && excludingValues.TryGetValue(variable.Name, out var excluding)
                    ? new VariableValue(
                        variable.Name,
                        variable.Type,
                        excluding ? BooleanValueNode.True : BooleanValueNode.False)
                    : variable;
        }

        return new VariableValueCollection(values);
    }

    private Dictionary<string, bool> CollectExcludingConditionValues()
    {
        var usages = new Dictionary<string, ConditionVariableUsage>();
        ConditionVariableWalker.Instance.Visit(Definition.SelectionSet, usages);

        var excludingValues = new Dictionary<string, bool>();

        foreach (var (name, usage) in usages)
        {
            switch (usage)
            {
                case ConditionVariableUsage.Include:
                    excludingValues.Add(name, false);
                    break;

                case ConditionVariableUsage.Skip:
                    excludingValues.Add(name, true);
                    break;
            }
        }

        return excludingValues;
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

    [Flags]
    private enum ConditionVariableUsage
    {
        Include = 1,
        Skip = 2,
        Other = 4
    }

    private sealed class ConditionVariableWalker : SyntaxWalker<Dictionary<string, ConditionVariableUsage>>
    {
        public static readonly ConditionVariableWalker Instance = new();

        private ConditionVariableWalker()
            : base(new SyntaxVisitorOptions { VisitDirectives = true, VisitArguments = true })
        {
        }

        protected override ISyntaxVisitorAction Enter(
            DirectiveNode node,
            Dictionary<string, ConditionVariableUsage> context)
        {
            if (node.Arguments is [{ Value: VariableNode variable }])
            {
                var name = node.Name.Value;

                if (name.Equals(DirectiveNames.Include.Name, StringComparison.Ordinal))
                {
                    Add(context, variable.Name.Value, ConditionVariableUsage.Include);
                    return Skip;
                }

                if (name.Equals(DirectiveNames.Skip.Name, StringComparison.Ordinal))
                {
                    Add(context, variable.Name.Value, ConditionVariableUsage.Skip);
                    return Skip;
                }
            }

            return base.Enter(node, context);
        }

        protected override ISyntaxVisitorAction Enter(
            VariableNode node,
            Dictionary<string, ConditionVariableUsage> context)
        {
            Add(context, node.Name.Value, ConditionVariableUsage.Other);
            return base.Enter(node, context);
        }

        private static void Add(
            Dictionary<string, ConditionVariableUsage> usages,
            string name,
            ConditionVariableUsage usage)
            => usages[name] = usages.GetValueOrDefault(name) | usage;
    }
}
