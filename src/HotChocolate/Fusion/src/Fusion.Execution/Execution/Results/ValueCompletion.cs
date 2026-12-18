using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Fusion.Types.Collections;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Execution.Results;

internal sealed partial class ValueCompletion : IDisposable
{
    private readonly FetchResultStore _store;
    private readonly int _maxDepth;
    private FusionSchemaDefinition _schema = default!;
    private IErrorHandler _errorHandler = default!;
    private bool _propagateNullValues;
    private IObjectTypeDefinition? _typeMemoA;
    private IObjectTypeDefinition? _typeMemoB;

    public ValueCompletion(FetchResultStore store, int maxDepth)
    {
        ArgumentNullException.ThrowIfNull(store);

        _store = store;
        _maxDepth = maxDepth;
    }

    /// <summary>
    /// Prepares the value completion for a request or subscription event
    /// that completes values against <paramref name="schema"/>.
    /// </summary>
    public void Initialize(
        FusionSchemaDefinition schema,
        IErrorHandler errorHandler,
        ErrorHandlingMode errorHandlingMode)
    {
        ArgumentNullException.ThrowIfNull(schema);

        _schema = schema;
        _errorHandler = errorHandler;
        _propagateNullValues = errorHandlingMode is not ErrorHandlingMode.Null;
        ResetSharedNulls();
        _typeMemoA = null;
        _typeMemoB = null;
    }

    /// <summary>
    /// Releases the request state so that the value completion can be initialized again.
    /// </summary>
    public void Clean()
    {
        _schema = default!;
        _errorHandler = default!;
        _propagateNullValues = false;
        ResetSharedNulls();
        _typeMemoA = null;
        _typeMemoB = null;
    }

    public void Dispose()
    {
        Clean();
        FetchResultStore.ReturnPooled(ref _sharedNullTargets);
    }

    /// <summary>
    /// Tries to complete the selection set data represented by <paramref name="target"/>.
    /// <paramref name="source"/>, checking for errors on the <paramref name="errorTrie"/>.
    /// </summary>
    /// <returns>
    /// <c>true</c>, if the execution can continue.
    /// <c>false</c>, if the execution needs to be halted.
    /// </returns>
    public bool BuildResult(
        SourceResultElement source,
        CompositeResultElement target,
        ErrorTrie? errorTrie,
        ResultSelectionSet resultSelectionSet)
    {
        var sourceSnapshot = source.CreateSnapshot();

        if (sourceSnapshot.ValueKind is not JsonValueKind.Object)
        {
            return BuildResultForInvalidSource(sourceSnapshot, target, resultSelectionSet, errorTrie);
        }

        if (errorTrie?.Error is { } lookupError)
        {
            AddFieldError(lookupError, target);
        }

        if (!target.TryGetObjectContext(out var objectContext))
        {
            objectContext = InitializeTargetObject(source, target);
        }
        else if (TryUpgradeOpaqueTarget(objectContext.SelectionSet, target, source))
        {
            objectContext = target.GetObjectContext();
        }

        if (resultSelectionSet.HasSourceResponseNameMappings)
        {
            foreach (var property in source.EnumerateObject())
            {
                CompositeResultElement resultField;
                Selection selection;
                string sourceResponseName;

                if (resultSelectionSet.TryMapSourceResponseName(
                    property,
                    objectContext.SelectionSet?.Type,
                    out var responseNameMapping))
                {
                    if (!objectContext.TryGetProperty(
                        responseNameMapping.ResponseNameUtf8,
                        out var mappedResultField,
                        out var mappedSelection))
                    {
                        continue;
                    }

                    resultField = mappedResultField;
                    selection = mappedSelection;
                    sourceResponseName = responseNameMapping.SourceResponseName;
                }
                else
                {
                    if (!objectContext.TryGetProperty(
                        property.NameSpan,
                        out resultField,
                        out selection))
                    {
                        continue;
                    }

                    sourceResponseName = selection.ResponseName;
                }

                var propertyValueSnapshot = property.Value.CreateSnapshot();

                if (errorTrie is null
                    && TryCompleteSimpleValue(propertyValueSnapshot, resultField, selection, resultSelectionSet))
                {
                    continue;
                }

                ErrorTrie? errorTrieForResponseName = null;
                errorTrie?.TryGetValue(sourceResponseName, out errorTrieForResponseName);

                var childSet = resultSelectionSet.TryGetChild(selection.ResponseName, objectContext.SelectionSet?.Type);
                if (!TryCompleteValue(
                        propertyValueSnapshot,
                        resultField,
                        errorTrieForResponseName,
                        selection,
                        0,
                        childSet)
                    && _propagateNullValues)
                {
                    return !PropagateNullValues(resultField);
                }
            }
        }
        else
        {
            var properties = sourceSnapshot.EnumeratePropertySnapshots();
            var propertySelections = GetPropertySelections(sourceSnapshot, objectContext);
            var propertyIndex = 0;

            while (properties.MoveNext())
            {
                CompositeResultElement resultField;
                Selection? selection;

                if (propertySelections is not null)
                {
                    selection = propertySelections[propertyIndex++];

                    if (selection is null)
                    {
                        continue;
                    }

                    resultField = objectContext.GetProperty(selection);
                }
                else if (!objectContext.TryGetProperty(
                    properties.Name, propertyIndex++, out resultField, out selection))
                {
                    continue;
                }

                var propertyValueSnapshot = properties.Value;

                if (errorTrie is null
                    && TryCompleteSimpleValue(propertyValueSnapshot, resultField, selection, resultSelectionSet))
                {
                    continue;
                }

                ErrorTrie? errorTrieForResponseName = null;
                errorTrie?.TryGetValue(selection.ResponseName, out errorTrieForResponseName);

                var childSet = resultSelectionSet.TryGetChild(selection.ResponseName, objectContext.SelectionSet?.Type);
                if (!TryCompleteValue(
                        propertyValueSnapshot,
                        resultField,
                        errorTrieForResponseName,
                        selection,
                        0,
                        childSet)
                    && _propagateNullValues)
                {
                    return !PropagateNullValues(resultField);
                }
            }
        }

        return true;
    }

    private CompositeObjectContext InitializeTargetObject(
        SourceResultElement source,
        CompositeResultElement target)
    {
        if (!TryGetSelectionContext(target, out var selection, out var type)
            || !type.IsCompositeType())
        {
            throw ThrowHelper.ValueCompletionMissingSelectionMetadata();
        }

        var objectType = GetType(type, source, isOpaque: false);
        var objectSelectionSet = selection.GetSelectionSet(objectType)!;

        target.InitializeObjectValue(objectSelectionSet, out var objectContext);
        return objectContext;
    }

    /// <summary>
    /// When a covering lookup imports concrete data (carrying a <c>__typename</c>) into an element
    /// that is still interface-typed from an <c>@interfaceObject</c> stand-in, upgrades the element
    /// to its concrete type so the identity-dependent fields have slots to complete into.
    /// </summary>
    /// <returns>
    /// <c>true</c>, if the target was upgraded. Any object context acquired for the
    /// target before the call is then stale and must be refetched.
    /// </returns>
    private bool TryUpgradeOpaqueTarget(
        SelectionSet? targetSelectionSet,
        CompositeResultElement target,
        SourceResultElement source)
    {
        if (targetSelectionSet is not { Type.Kind: TypeKind.Interface } interfaceSet
            || interfaceSet.DeclaringSelection is not { } parentSelection)
        {
            return false;
        }

        if (!source.TryGetProperty(IntrospectionFieldNames.TypeNameSpan, out var typeName)
            || typeName.ValueKind is not JsonValueKind.String)
        {
            return false;
        }

        var concreteType = _schema.Types.GetType<IObjectTypeDefinition>(typeName.AssertString());

        if (!parentSelection.IsInternal
            && concreteType is IInaccessibleProvider { IsInaccessible: true })
        {
            _store.Result.RequireNullMarkerFinalization();
        }

        var concreteSelectionSet = parentSelection.GetSelectionSet(concreteType)!;
        _store.Result.UpgradeObject(target, concreteSelectionSet);
        return true;
    }

    /// <summary>
    /// Completes the selection set of <paramref name="target"/> for a <c>null</c>
    /// source, applying per-field nullability so that non-null fields produce a
    /// non-null violation and nullable fields are set to <c>null</c>.
    /// </summary>
    /// <returns>
    /// <c>true</c>, if the execution can continue.
    /// <c>false</c>, if the execution needs to be halted.
    /// </returns>
    private bool CompleteNullSource(
        CompositeResultElement target,
        ResultSelectionSet resultSelectionSet)
        => TryCompleteMissingFields(target, resultSelectionSet, 0, out var didPropagateToRoot)
            || !didPropagateToRoot;

    /// <summary>
    /// Completes the fields that <paramref name="resultSelectionSet"/> selects in
    /// <paramref name="value"/> for a <c>null</c> source, or in each element when
    /// <paramref name="value"/> is a list.
    /// </summary>
    /// <returns>
    /// <c>true</c>, if every field was completed.
    /// <c>false</c>, if a null propagated; <paramref name="didPropagateToRoot"/> tells whether
    /// it reached the root.
    /// </returns>
    private bool TryCompleteMissingValues(
        CompositeResultElement value,
        ResultSelectionSet resultSelectionSet,
        int depth,
        out bool didPropagateToRoot)
    {
        didPropagateToRoot = false;

        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                return TryCompleteMissingFields(
                    value,
                    resultSelectionSet,
                    depth,
                    out didPropagateToRoot);

            case JsonValueKind.Array:
                AssertDepthAllowed(ref depth);

                foreach (var element in value.EnumerateArray())
                {
                    if (!TryCompleteMissingValues(
                        element,
                        resultSelectionSet,
                        depth,
                        out didPropagateToRoot))
                    {
                        return false;
                    }
                }

                return true;

            default:
                return true;
        }
    }

    /// <summary>
    /// Completes the fields that <paramref name="resultSelectionSet"/> selects on the object
    /// <paramref name="target"/> for a <c>null</c> source. A field that no fetch provided is
    /// completed as <c>null</c>, and a field that holds an object or a list is completed
    /// recursively.
    /// </summary>
    /// <returns>
    /// <c>true</c>, if every field was completed.
    /// <c>false</c>, if a null propagated; <paramref name="didPropagateToRoot"/> tells whether
    /// it reached the root.
    /// </returns>
    private bool TryCompleteMissingFields(
        CompositeResultElement target,
        ResultSelectionSet resultSelectionSet,
        int depth,
        out bool didPropagateToRoot)
    {
        didPropagateToRoot = false;

        if (!target.TryGetObjectContext(out var objectContext)
            || objectContext.SelectionSet is not { } selectionSet)
        {
            return true;
        }

        AssertDepthAllowed(ref depth);

        foreach (var responseName in resultSelectionSet.ResponseNames)
        {
            if (!objectContext.TryGetVisibleProperty(responseName, out var field, out var selection)
                || selection.Field.IsIntrospectionField
                || !resultSelectionSet.TryGetSelection(
                    responseName,
                    selectionSet.Type,
                    out var childSet))
            {
                continue;
            }

            if (field.ValueKind is not JsonValueKind.Undefined)
            {
                if (childSet is not null
                    && !TryCompleteMissingValues(field, childSet, depth, out didPropagateToRoot))
                {
                    return false;
                }

                continue;
            }

            if (!TryCompleteNullValue(
                    JsonValueKind.Null,
                    field,
                    errorTrie: null,
                    selection,
                    childSet)
                && _propagateNullValues)
            {
                didPropagateToRoot = PropagateNullValues(field);
                return false;
            }
        }

        return true;
    }

    private static bool TryInitializeTargetObject(CompositeResultElement target)
    {
        if (!TryGetSelectionContext(target, out var selection, out var type)
            || type.NamedType() is not IComplexTypeDefinition complexType)
        {
            return false;
        }

        if (selection.IsLeaf)
        {
            return false;
        }

        target.SetObjectValue(selection.GetSelectionSet(complexType)!);
        return true;
    }

    private static bool TryGetSelectionContext(
        CompositeResultElement target,
        [NotNullWhen(true)] out Selection? selection,
        [NotNullWhen(true)] out IType? type)
    {
        // Fast path: a direct-field target carries its own selection on the
        // preceding property row. Reading that selection once lets us derive
        // the type from it, avoiding a second metadb read via the Type getter.
        selection = target.Selection;

        if (selection is not null)
        {
            type = selection.Type;
            return true;
        }

        type = target.Type;

        if (type is null)
        {
            selection = null;
            return false;
        }

        var current = target;
        while ((selection = current.Selection) is null)
        {
            var parent = current.Parent;
            if (parent.IsNullOrInvalidated)
            {
                type = null;
                return false;
            }

            current = parent;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryCompleteSimpleValue(
        SourceResultElementSnapshot source,
        CompositeResultElement target,
        Selection selection,
        ResultSelectionSet? parent)
    {
        var token = source.TokenType;

        if (token is < JsonTokenType.String or > JsonTokenType.Null)
        {
            return false;
        }

        if (token is JsonTokenType.Null)
        {
            if (selection.IsNullableLeaf)
            {
                target.SetNullValue();
            }
            else if (!selection.IsNonNull && selection.CanMergeFieldResults && parent is not null
                && parent.Fragments.IsEmpty)
            {
                RecordNullableSharedField(target, selection, parent);
            }
            else
            {
                return false;
            }
        }
        else if (token is JsonTokenType.String && selection.IsEnumValue)
        {
            CompleteEnumValue(source, target, Unsafe.As<FusionEnumTypeDefinition>(selection.NamedType));
        }
        else
        {
            target.SetLeafValue(source);
        }

        return true;
    }

    /// <summary>
    /// Completes a source value against the field type of <paramref name="selection"/>.
    /// The type shape is read from facts precomputed on the selection, so a call
    /// site completing a value against any other type must not use this method.
    /// </summary>
    private bool TryCompleteValue(
        SourceResultElementSnapshot source,
        CompositeResultElement target,
        ErrorTrie? errorTrie,
        Selection selection,
        int depth,
        ResultSelectionSet? resultSelectionSet)
    {
        if (source.TokenType is JsonTokenType.Null or JsonTokenType.None)
        {
            return TryCompleteNullValue(
                source.ValueKind,
                target,
                errorTrie,
                selection,
                resultSelectionSet);
        }

        // An error on a field that still has a value is forwarded without nulling the value.
        if (errorTrie?.Error is { } fieldError)
        {
            AddFieldError(fieldError, target);
        }

        switch (selection.UnwrappedKind)
        {
            case TypeKind.List:
                // The element shape of the first list level is precomputed on the
                // selection, so it is guaranteed to be present here.
                return TryCompleteList(
                    source,
                    target,
                    errorTrie,
                    selection,
                    selection.ListElementType!,
                    selection.ListElementKind,
                    selection.IsNonNullListElement,
                    depth,
                    resultSelectionSet);

            case TypeKind.Object:
                return TryCompleteObjectValue(
                    selection,
                    source,
                    errorTrie,
                    depth,
                    target,
                    resultSelectionSet);

            case TypeKind.Interface or TypeKind.Union:
                return TryCompleteAbstractValue(
                    source,
                    target,
                    errorTrie,
                    selection,
                    depth,
                    resultSelectionSet,
                    isNewListItem: false);

            case TypeKind.Scalar:
                target.SetLeafValue(source);
                return true;

            case TypeKind.Enum:
                CompleteEnumValue(source, target, selection);
                return true;

            default:
                throw ThrowHelper.ValueCompletionTypeNotSupported(selection.UnwrappedType);
        }
    }

    /// <summary>
    /// Completes a <c>null</c> or undefined source value against <paramref name="selection"/>.
    /// </summary>
    /// <returns>
    /// <c>true</c>, if the execution can continue.
    /// <c>false</c>, if the null must propagate to the parent.
    /// </returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryCompleteNullValue(
        JsonValueKind sourceValueKind,
        CompositeResultElement target,
        ErrorTrie? errorTrie,
        Selection selection,
        ResultSelectionSet? resultSelectionSet)
    {
        if ((!selection.IsNonNull || errorTrie is { Count: > 0 })
            && (sourceValueKind is JsonValueKind.Null || errorTrie is not null)
            && CanMergeFieldResults(target, selection))
        {
            RecordSharedNull(target, selection, selection.Type, resultSelectionSet, errorTrie);

            return true;
        }

        if (errorTrie is { Count: > 0 })
        {
            ForwardSourceErrors(errorTrie, target, selection.Type, selection, resultSelectionSet);
        }
        else if (errorTrie?.Error is { } error)
        {
            AddFieldError(error, target);
        }
        else if (selection.IsNonNull)
        {
            ReportNonNullViolation(target);
        }

        if (errorTrie is { Error: not null } or { Count: > 0 })
        {
            if (selection.IsNonNull)
            {
                if (_propagateNullValues)
                {
                    return false;
                }

                _missingFields.Cover(target);
            }

            return true;
        }

        if (selection.IsInternal && sourceValueKind is JsonValueKind.Undefined)
        {
            return true;
        }

        if (!selection.IsNonNull || !_propagateNullValues)
        {
            target.SetNullValue();

            return true;
        }

        return false;
    }

    /// <summary>
    /// Completes the elements of a nested list. The element shape of nested list
    /// levels is not precomputed on the selection, so it is derived from
    /// <paramref name="type"/> per invocation.
    /// </summary>
    private bool TryCompleteNestedList(
        SourceResultElementSnapshot source,
        CompositeResultElement target,
        ErrorTrie? errorTrie,
        Selection selection,
        IType type,
        int depth,
        ResultSelectionSet? resultSelectionSet)
    {
        var elementType = type.ElementType();
        var elementTypeKind = elementType.Kind;
        var isNonNull = elementTypeKind is TypeKind.NonNull;

        if (isNonNull)
        {
            elementTypeKind = Unsafe.As<IType, NonNullType>(ref elementType).NullableType.Kind;
        }

        return TryCompleteList(
            source,
            target,
            errorTrie,
            selection,
            elementType,
            elementTypeKind,
            isNonNull,
            depth,
            resultSelectionSet);
    }

    private bool TryCompleteList(
        SourceResultElementSnapshot source,
        CompositeResultElement target,
        ErrorTrie? errorTrie,
        Selection selection,
        IType elementType,
        TypeKind elementTypeKind,
        bool isNonNull,
        int depth,
        ResultSelectionSet? resultSelectionSet)
    {
        AssertDepthAllowed(ref depth);

        // A shared list slot may already be populated by a sibling subgraph
        // result. Create the array only on the first write; otherwise reuse it
        // so sibling contributions accumulate through the positional merge below.
        CompositeResultElement.ArrayEnumerator targetEnumerator;

        var isNewList = target.ValueKind is JsonValueKind.Undefined;

        if (isNewList)
        {
            targetEnumerator = target.InitializeArrayValue(source.GetArrayLength());
        }
        else if (target.IsNullOrInvalidated && errorTrie is null or { Count: 0 })
        {
            return true;
        }
        else if (target.ValueKind is not JsonValueKind.Array
            || target.GetArrayLength() != source.GetArrayLength())
        {
            return ReportSharedListLengthMismatch(target);
        }
        else
        {
            targetEnumerator = target.EnumerateArray().GetEnumerator();
        }

        var listObjectType = elementTypeKind is TypeKind.Object
            ? (IComplexTypeDefinition)selection.NamedType
            : null;
        SelectionSet? listObjectSelectionSet = null;
        var i = 0;
        var elements = source.EnumerateElementSnapshots();
        ClientErrorPath? listPath = null;

        while (elements.MoveNext())
        {
            ErrorTrie? errorTrieForIndex = null;

            errorTrie?.TryGetValue(i, out errorTrieForIndex);

            var targetElement = targetEnumerator.NextElement();
            var elementSnapshot = elements.Current;
            if (elementSnapshot.TokenType is JsonTokenType.Null or JsonTokenType.None)
            {
                if ((!isNonNull || errorTrieForIndex is { Count: > 0 })
                    && CanMergeFieldResults(targetElement, selection))
                {
                    RecordSharedNull(targetElement, selection, elementType, resultSelectionSet, errorTrieForIndex);
                    goto TryCompleteList_MoveNext;
                }

                if (errorTrieForIndex is { Count: > 0 })
                {
                    var itemPath = (listPath ??= GetErrorPath(target)).ForIndex(i);
                    ForwardSourceErrors(
                        errorTrieForIndex,
                        itemPath.ForSourceErrors(elementType, selection, resultSelectionSet));
                }
                else if (errorTrieForIndex?.Error is { } elementError)
                {
                    ReportError(elementError, (listPath ??= GetErrorPath(target)).ForIndex(i).PublicPrefix);
                }
                else if (isNonNull)
                {
                    ReportNonNullViolation(targetElement);
                }

                if (isNonNull && _propagateNullValues)
                {
                    return TryCompleteNullContainer(target);
                }

                targetElement.SetNullValue();
                goto TryCompleteList_MoveNext;
            }

            if (errorTrieForIndex?.Error is { } itemError)
            {
                ReportError(itemError, (listPath ??= GetErrorPath(target)).ForIndex(i).PublicPrefix);
            }

            bool completed;

            switch (elementTypeKind)
            {
                case TypeKind.List:
                    completed = TryCompleteNestedList(
                        elementSnapshot,
                        targetElement,
                        errorTrieForIndex,
                        selection,
                        elementType,
                        depth,
                        resultSelectionSet);
                    break;

                case TypeKind.Scalar:
                    targetElement.SetLeafValue(elementSnapshot);
                    completed = true;
                    break;

                case TypeKind.Enum:
                    CompleteEnumValue(elementSnapshot, targetElement, selection);
                    completed = true;
                    break;

                case TypeKind.Interface or TypeKind.Union:
                    completed = TryCompleteAbstractValue(
                        elementSnapshot,
                        targetElement,
                        errorTrieForIndex,
                        selection,
                        depth,
                        resultSelectionSet,
                        isNewList);
                    break;

                default:
                    if (isNewList)
                    {
                        listObjectSelectionSet ??= selection.GetSelectionSet(listObjectType!);
                    }

                    completed = TryCompleteObjectValue(
                        elementSnapshot,
                        targetElement,
                        errorTrieForIndex,
                        selection,
                        listObjectType!,
                        depth,
                        resultSelectionSet,
                        listObjectSelectionSet);
                    break;
            }

            if (!completed)
            {
                if (isNonNull)
                {
                    return TryCompleteNullContainer(target);
                }

                targetElement.SetNullValue();
                goto TryCompleteList_MoveNext;
            }

TryCompleteList_MoveNext:
            i++;
        }

        return true;
    }

    private static bool TryCompleteNullContainer(CompositeResultElement target)
    {
        if (!target.IsNullable)
        {
            return false;
        }

        target.SetNullValue();
        return true;
    }

    /// <summary>
    /// Reports that a shared list slot cannot be merged by position because the
    /// sibling results have different lengths.
    /// </summary>
    /// <returns>
    /// <c>true</c>, if the execution can continue.
    /// <c>false</c>, if the null must propagate to the parent.
    /// </returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool ReportSharedListLengthMismatch(CompositeResultElement target)
    {
        // Non-keyed sibling lists can only be merged by position, which
        // requires an identical length. A differing shape cannot be
        // correlated, so surface an execution error and let the configured
        // null handling apply instead of silently misaligning elements.
        _store.AddError(_errorHandler.Handle(ErrorHelper.SharedListLengthMismatch(target.Path)));

        return !_propagateNullValues;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CompleteEnumValue(
        SourceResultElementSnapshot source,
        CompositeResultElement target,
        Selection selection)
    {
        // Reached from dispatch arms guarded only by the type-system enum kind, which
        // does not guarantee the concrete Fusion CLR type, so the pattern match stays
        // as a defensive check that masks any other definition to null. A string that
        // is an accessible member of the composite enum is written through; anything
        // else (a value unknown to or inaccessible from the composite schema, or a
        // non-string kind) is masked to null so it can never leak past the gateway.
        // The raw UTF-8 payload may contain JSON escape sequences, but GraphQL enum
        // names are [A-Za-z0-9_] only, so an escaped payload cannot match any name
        // and correctly falls through to masking.
        if (selection.NamedType is FusionEnumTypeDefinition enumType
            && source.TokenType is JsonTokenType.String
            && enumType.Values.ContainsName(source.ValueSpan))
        {
            target.SetLeafValue(source);
        }
        else
        {
            target.SetNullValue();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CompleteEnumValue(
        SourceResultElementSnapshot source,
        CompositeResultElement target,
        FusionEnumTypeDefinition enumType)
    {
        // Reached only from call sites guarded by Selection.IsEnumValue, which
        // guarantees that the selection's named type is a FusionEnumTypeDefinition.
        // The masking semantics match the selection-based overload above.
        if (source.TokenType is JsonTokenType.String
            && enumType.Values.ContainsName(source.ValueSpan))
        {
            target.SetLeafValue(source);
        }
        else
        {
            target.SetNullValue();
        }
    }

    private bool TryCompleteObjectValue(
        Selection parentSelection,
        SourceResultElementSnapshot source,
        ErrorTrie? errorTrie,
        int depth,
        CompositeResultElement target,
        ResultSelectionSet? resultSelectionSet)
    {
        var namedType = parentSelection.NamedType;
        var objectType = Unsafe.As<ITypeDefinition, IObjectTypeDefinition>(ref namedType);

        return TryCompleteObjectValue(
            source,
            target,
            errorTrie,
            parentSelection,
            objectType,
            depth,
            resultSelectionSet,
            newItemSelectionSet: null);
    }

    private bool TryCompleteObjectValue(
        SourceResultElementSnapshot source,
        CompositeResultElement target,
        ErrorTrie? errorTrie,
        Selection parentSelection,
        IComplexTypeDefinition objectType,
        int depth,
        ResultSelectionSet? resultSelectionSet,
        SelectionSet? newItemSelectionSet)
    {
        AssertDepthAllowed(ref depth);

        CompositeObjectContext objectContext;
        if (newItemSelectionSet is not null)
        {
            target.InitializeObjectValue(newItemSelectionSet, out objectContext);
        }
        else if (target.IsNullOrInvalidated && errorTrie is null or { Count: 0 })
        {
            return true;
        }
        else if (!target.TryGetObjectContext(out objectContext))
        {
            var objectSelectionSet = parentSelection.GetSelectionSet(objectType)
                ?? throw ThrowHelper.ValueCompletionMissingSelectionSet();
            target.InitializeObjectValue(objectSelectionSet, out objectContext);
        }

        if (resultSelectionSet is { HasSourceResponseNameMappings: true })
        {
            return TryCompleteMappedObjectProperties(
                source,
                errorTrie,
                objectType,
                depth,
                resultSelectionSet,
                objectContext)
                || TryCompleteNullContainer(target);
        }

        var properties = source.EnumeratePropertySnapshots();
        var propertySelections = GetPropertySelections(source, objectContext);
        var propertyIndex = 0;

        while (properties.MoveNext())
        {
            CompositeResultElement targetProperty;
            Selection? selection;

            if (propertySelections is not null)
            {
                selection = propertySelections[propertyIndex++];

                if (selection is null)
                {
                    continue;
                }

                targetProperty = objectContext.GetProperty(selection);
            }
            else if (!objectContext.TryGetProperty(
                properties.Name, propertyIndex++, out targetProperty, out selection))
            {
                continue;
            }

            var propertyValueSnapshot = properties.Value;

            ErrorTrie? errorTrieForResponseName = null;
            if (errorTrie is null || !errorTrie.TryGetValue(selection.ResponseName, out errorTrieForResponseName))
            {
                if (TryCompleteSimpleValue(propertyValueSnapshot, targetProperty, selection, resultSelectionSet))
                {
                    continue;
                }

                if (propertyValueSnapshot.TokenType is JsonTokenType.StartObject
                    && selection.UnwrappedKind is TypeKind.Object)
                {
                    var namedType = selection.NamedType;

                    if (!TryCompleteObjectValue(
                        propertyValueSnapshot,
                        targetProperty,
                        errorTrie: null,
                        selection,
                        Unsafe.As<ITypeDefinition, IObjectTypeDefinition>(ref namedType),
                        depth,
                        resultSelectionSet?.TryGetChild(selection.ResponseName, objectType),
                        newItemSelectionSet: null))
                    {
                        return TryCompleteNullContainer(target);
                    }

                    continue;
                }

                if (propertyValueSnapshot.TokenType is JsonTokenType.StartArray
                    && selection.UnwrappedKind is TypeKind.List)
                {
                    if (!TryCompleteList(
                        propertyValueSnapshot,
                        targetProperty,
                        errorTrie: null,
                        selection,
                        selection.ListElementType!,
                        selection.ListElementKind,
                        selection.IsNonNullListElement,
                        depth,
                        selection.IsLeaf
                            ? null
                            : resultSelectionSet?.TryGetChild(selection.ResponseName, objectType)))
                    {
                        return TryCompleteNullContainer(target);
                    }

                    continue;
                }
            }

            var childSet = resultSelectionSet?.TryGetChild(selection.ResponseName, objectType);
            if (!TryCompleteValue(
                    propertyValueSnapshot,
                    targetProperty,
                    errorTrieForResponseName,
                    selection,
                    depth,
                    childSet))
            {
                return TryCompleteNullContainer(target);
            }
        }

        return true;
    }

    /// <summary>
    /// Gets the selection that every property of <paramref name="source"/> is completed into, in
    /// the order of the properties, with <c>null</c> for a property that is not selected. Returns
    /// <c>null</c> when the properties have to be looked up by their names. The selections are
    /// known when the source object has exactly the fields that its source schema operation
    /// selects, in the order of the operation.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Selection?[]? GetPropertySelections(
        SourceResultElementSnapshot source,
        CompositeObjectContext objectContext)
        => objectContext.HasSelectionProperties
            ? source.GetPropertySelections(objectContext.SelectionSet!)
            : null;

    /// <summary>
    /// Completes the properties of a source object whose result selection set maps
    /// source response names to different composite response names.
    /// </summary>
    /// <returns>
    /// <c>true</c>, if the object was completed.
    /// <c>false</c>, if a non-null violation must propagate to the parent.
    /// </returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryCompleteMappedObjectProperties(
        SourceResultElementSnapshot source,
        ErrorTrie? errorTrie,
        IComplexTypeDefinition objectType,
        int depth,
        ResultSelectionSet resultSelectionSet,
        CompositeObjectContext objectContext)
    {
        foreach (var property in source.EnumerateObject())
        {
            CompositeResultElement targetProperty;
            Selection selection;
            string sourceResponseName;

            if (resultSelectionSet.TryMapSourceResponseName(
                property,
                objectType,
                out var responseNameMapping))
            {
                if (!objectContext.TryGetProperty(
                    responseNameMapping.ResponseNameUtf8,
                    out var mappedTargetProperty,
                    out var mappedSelection))
                {
                    continue;
                }

                targetProperty = mappedTargetProperty;
                selection = mappedSelection;
                sourceResponseName = responseNameMapping.SourceResponseName;
            }
            else
            {
                if (!objectContext.TryGetProperty(
                    property.NameSpan,
                    out targetProperty,
                    out selection))
                {
                    continue;
                }

                sourceResponseName = selection.ResponseName;
            }

            var propertyValueSnapshot = property.Value.CreateSnapshot();

            if (errorTrie is null
                && TryCompleteSimpleValue(propertyValueSnapshot, targetProperty, selection, resultSelectionSet))
            {
                continue;
            }

            ErrorTrie? errorTrieForResponseName = null;
            errorTrie?.TryGetValue(sourceResponseName, out errorTrieForResponseName);

            var childSet = resultSelectionSet.TryGetChild(selection.ResponseName, objectType);
            if (!TryCompleteValue(
                    propertyValueSnapshot,
                    targetProperty,
                    errorTrieForResponseName,
                    selection,
                    depth,
                    childSet))
            {
                return false;
            }
        }

        return true;
    }

    private bool TryCompleteAbstractValue(
        SourceResultElementSnapshot source,
        CompositeResultElement target,
        ErrorTrie? errorTrie,
        Selection selection,
        int depth,
        ResultSelectionSet? resultSelectionSet,
        bool isNewListItem)
    {
        var isOpaque = resultSelectionSet?.ProducesOpaqueElements ?? false;
        var objectType = GetType(selection.NamedType, source.Element, isOpaque);

        if (!selection.IsInternal
            && objectType is IInaccessibleProvider { IsInaccessible: true })
        {
            _store.Result.RequireNullMarkerFinalization();
        }

        return TryCompleteObjectValue(
            source,
            target,
            errorTrie,
            selection,
            objectType,
            depth,
            resultSelectionSet,
            isNewListItem ? selection.GetSelectionSet(objectType) : null);
    }

    /// <summary>
    /// Resolves the runtime object type for a value whose type is not selection
    /// derived, walking the wrappers of <paramref name="type"/> dynamically.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private IComplexTypeDefinition GetType(IType type, SourceResultElement data, bool isOpaque)
        => GetType(type.NamedType(), data, isOpaque);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private IComplexTypeDefinition GetType(ITypeDefinition namedType, SourceResultElement data, bool isOpaque)
    {
        if (namedType is IObjectTypeDefinition objectType)
        {
            return objectType;
        }

        // An opaque @interfaceObject value carries no authoritative __typename in the stand-in's
        // result, so it completes interface-typed against the interface's declared fields and only
        // recovers its concrete identity through the covering lookup.
        if (isOpaque)
        {
            return (IComplexTypeDefinition)namedType;
        }

        var typeNameElement = data.GetProperty(IntrospectionFieldNames.TypeNameSpan);

        // Small implementer sets resolve the type by comparing the raw UTF-8 __typename
        // bytes directly. Beyond 4 candidates the linear scan loses to the dictionary
        // lookup, so larger sets use the memo below.
        if (TryResolveType(typeNameElement, namedType, out var resolvedType))
        {
            return resolvedType;
        }

        // The memo only fronts the large-set fallback below; small implementer sets are
        // fully handled by TryResolveType above.
        var rawTypeName = typeNameElement.AssertUtf8String();

        if (_typeMemoA is { } typeA && Ascii.Equals(rawTypeName, typeA.Name))
        {
            return typeA;
        }

        // Two-slot MRU: a slot B hit swaps the slots so the type just seen is
        // checked first for the next element.
        if (_typeMemoB is { } typeB && Ascii.Equals(rawTypeName, typeB.Name))
        {
            _typeMemoB = _typeMemoA;
            _typeMemoA = typeB;
            return typeB;
        }

        var missedType = _schema.Types.GetType<IObjectTypeDefinition>(rawTypeName);
        _typeMemoB = _typeMemoA;
        _typeMemoA = missedType;
        return missedType;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool TryResolveType(
        SourceResultElement typeNameElement,
        ITypeDefinition abstractType,
        [NotNullWhen(true)] out FusionObjectTypeDefinition? objectType)
    {
        // Fusion type names are validated GraphQL names, so ASCII equality is equivalent to
        // comparing their UTF-8 encoding with ordinal semantics.
        if (abstractType is FusionUnionTypeDefinition unionType)
        {
            var possibleTypes = unionType.Types;

            if (possibleTypes.Count is > 0
                and <= FusionInterfaceTypeDefinition.MaxTypeNameLookupTypes)
            {
                return TryResolveUnionType(typeNameElement, possibleTypes, out objectType);
            }
        }
        else if (abstractType is FusionInterfaceTypeDefinition interfaceType)
        {
            var possibleTypes = interfaceType.TypeNameLookupTypes;

            if (!possibleTypes.IsDefaultOrEmpty)
            {
                return TryResolveInterfaceType(typeNameElement, possibleTypes, out objectType);
            }
        }

        objectType = null;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryResolveUnionType(
        SourceResultElement typeNameElement,
        FusionObjectTypeDefinitionCollection possibleTypes,
        [NotNullWhen(true)] out FusionObjectTypeDefinition? objectType)
    {
        var typeName = typeNameElement.AssertUtf8String();

        for (var i = 0; i < possibleTypes.Count; i++)
        {
            var possibleType = possibleTypes[i];

            if (Ascii.Equals(typeName, possibleType.Name))
            {
                objectType = possibleType;
                return true;
            }
        }

        objectType = null;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryResolveInterfaceType(
        SourceResultElement typeNameElement,
        ImmutableArray<FusionObjectTypeDefinition> possibleTypes,
        [NotNullWhen(true)] out FusionObjectTypeDefinition? objectType)
    {
        var typeName = typeNameElement.AssertUtf8String();

        for (var i = 0; i < possibleTypes.Length; i++)
        {
            var possibleType = possibleTypes[i];

            if (Ascii.Equals(typeName, possibleType.Name))
            {
                objectType = possibleType;
                return true;
            }
        }

        objectType = null;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AssertDepthAllowed(ref int depth)
    {
        depth++;

        if (depth > _maxDepth)
        {
            throw ThrowHelper.ValueCompletionDepthNotAllowed(depth);
        }
    }
}

file static class ValueCompletionExtensions
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static IType ElementType(this IType type)
        => type switch
        {
            ListType listType => listType.ElementType,
            NonNullType { NullableType: ListType listType } => listType.ElementType,
            _ => throw ThrowHelper.ValueCompletionListTypeExpected(type)
        };
}
