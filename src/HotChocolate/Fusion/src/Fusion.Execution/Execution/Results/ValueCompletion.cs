using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Fusion.Types.Collections;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Execution.Results;

internal sealed class ValueCompletion
{
    private readonly FetchResultStore _store;
    private readonly int _maxDepth;
    private FusionSchemaDefinition _schema = default!;
    private IErrorHandler _errorHandler = default!;
    private bool _propagateNullValues;
    private List<SharedNull>? _sharedNulls;
    private MissingFields _missingFields;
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
        _sharedNulls?.Clear();
        _missingFields.Reset();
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
        _sharedNulls?.Clear();
        _missingFields.Reset();
        _typeMemoA = null;
        _typeMemoB = null;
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
                var propertyValueKind = propertyValueSnapshot.ValueKind;

                if (errorTrie is null && propertyValueKind.IsScalarValue())
                {
                    if (propertyValueKind is JsonValueKind.String && selection.IsEnumValue)
                    {
                        CompleteEnumValue(
                            propertyValueSnapshot,
                            resultField,
                            Unsafe.As<FusionEnumTypeDefinition>(selection.NamedType));
                        continue;
                    }

                    resultField.SetLeafValue(propertyValueSnapshot);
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
                else if (!objectContext.TryGetProperty(properties.Name, out resultField, out selection))
                {
                    continue;
                }

                var propertyValueSnapshot = properties.Value;
                var propertyValueKind = propertyValueSnapshot.ValueKind;

                // Fast path: when there are no errors and the source value is a
                // scalar (string, number, bool) we can set it directly without
                // going through the full TryCompleteValue type-dispatch chain.
                if (errorTrie is null && propertyValueKind.IsScalarValue())
                {
                    if (propertyValueKind is JsonValueKind.String && selection.IsEnumValue)
                    {
                        CompleteEnumValue(
                            propertyValueSnapshot,
                            resultField,
                            Unsafe.As<FusionEnumTypeDefinition>(selection.NamedType));
                        continue;
                    }

                    resultField.SetLeafValue(propertyValueSnapshot);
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
            throw new InvalidOperationException(
                "Cannot initialize a result object without selection metadata.");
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
    /// Tries to <c>null</c> and assign the <paramref name="error"/> to the path
    /// of each field selected by <paramref name="resultSelectionSet"/>.
    /// </summary>
    /// <returns>
    /// <c>true</c>, if the execution can continue.
    /// <c>false</c>, if the execution needs to be halted.
    /// </returns>
    public bool BuildErrorResult(
        CompositeResultElement target,
        ResultSelectionSet resultSelectionSet,
        IError error,
        CompactPath path)
    {
        if (target.IsNullOrInvalidated)
        {
            return true;
        }

        var errorPath = GetErrorPath(path, target.Operation);

        if (!errorPath.IsComplete)
        {
            ReportError(error, errorPath.PublicPrefix);

            return CompleteErrorResult(target, resultSelectionSet);
        }

        var objectType = target.SelectionSet?.Type;

        // Every field of the failed fetch reports the error before any null
        // propagation runs, since a propagation can null the target and leave
        // the remaining fields nowhere to land.
        foreach (var responseName in resultSelectionSet.ResponseNames)
        {
            if (target.TryGetProperty(responseName, out var fieldResult)
                && !fieldResult.IsInternal
                && !fieldResult.IsExcluded
                && resultSelectionSet.TryGetSelection(responseName, objectType, out _))
            {
                ReportError(error, errorPath.ForField(responseName));
            }
        }

        return CompleteErrorResult(target, resultSelectionSet);
    }

    public bool BuildErrorResult(Path path, IError error)
    {
        var reachablePath = path;

        while (!reachablePath.IsRoot)
        {
            if (_store.TryGetResult(reachablePath, out var fieldResult)
                && fieldResult.Selection is { } selection)
            {
                var errorPath = GetErrorPath(fieldResult);

                return ApplyFieldError(fieldResult, selection, error, errorPath.ResolveDescendant(path));
            }

            reachablePath = reachablePath.Parent;
        }

        ReportError(error, path);
        return true;
    }

    public bool CompleteErrorResult(
        CompositeResultElement target,
        ResultSelectionSet resultSelectionSet)
    {
        var objectType = target.SelectionSet?.Type;

        foreach (var responseName in resultSelectionSet.ResponseNames)
        {
            if (target.IsNullOrInvalidated)
            {
                return true;
            }

            if (!target.TryGetProperty(responseName, out var fieldResult)
                || fieldResult.IsInternal
                || fieldResult.IsExcluded
                || fieldResult.Selection is not { IsNonNull: true } selection
                || fieldResult.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)
                || !resultSelectionSet.TryGetSelection(responseName, objectType, out _))
            {
                continue;
            }

            if (CanMergeFieldResults(fieldResult, selection) && IsDeferredSharedNull(fieldResult))
            {
                continue;
            }

            if (!_propagateNullValues)
            {
                _missingFields.Cover(fieldResult);
            }
            else if (PropagateNullValues(fieldResult))
            {
                return false;
            }
        }

        return true;
    }

    internal bool HasPendingSharedNulls => _sharedNulls is { Count: > 0 };

    public void FinalizeResult(PolicyEvaluationResult policyResult)
    {
        var root = _store.Result.Data;
        FinalizeInaccessibleRuntimeTypes(root);

        if (policyResult.RequiresFinalization)
        {
            VisitDeniedSelections(root, policyResult);
        }

        ReconcileSharedNulls(policyResult);

        if (!CompleteMissingFields(root, policyResult))
        {
            root.Invalidate();
        }
    }

    private void ReconcileSharedNulls(PolicyEvaluationResult policyResult)
    {
        var sourceErrorCount = _store.Errors?.Count ?? 0;
        HashSet<Path>? reportedParentErrors = null;

        if (_sharedNulls is { Count: > 0 })
        {
            foreach (var (recordedTarget, layoutVersion, selections, directError, hasDescendants) in _sharedNulls)
            {
                _missingFields.BeginContribution();
                var target = recordedTarget;

                if (layoutVersion == _store.Result.LayoutVersion
                    || _store.TryGetResult(recordedTarget.CompactPath, out target))
                {
                    CollectMissingSharedFields(
                        target, selections, policyResult, directError is not null || hasDescendants);
                }

                if (directError is not null)
                {
                    var path = ResolveDirectErrorPath(recordedTarget, hasDescendants, sourceErrorCount);

                    if (_sharedNulls.Count == 1 || (reportedParentErrors ??= []).Add(path))
                    {
                        ReportError(directError, path);
                    }
                }
            }

            _sharedNulls.Clear();
        }
    }

    private bool CompleteMissingFields(CompositeResultElement target, PolicyEvaluationResult policyResult)
    {
        if (!_missingFields.NeedsCompletion(target) || target.IsNullMarker || target.IsNullOrInvalidated)
        {
            return true;
        }

        switch (target.ValueKind)
        {
            case JsonValueKind.Undefined:
                if (!_missingFields.HasSourceError(target))
                {
                    ReportNonNullViolation(target);
                }

                target.SetNullValue();

                return !_propagateNullValues;

            case JsonValueKind.Array:
                foreach (var item in target.EnumerateArray())
                {
                    if (!CompleteMissingFields(item, policyResult))
                    {
                        if (!item.IsNullable)
                        {
                            return false;
                        }

                        item.SetNullValue();
                    }
                }
                break;

            case JsonValueKind.Object when target.SelectionSet is { } selections:
                foreach (var selection in selections.Selections)
                {
                    if (!ShouldCompleteField(selection, policyResult))
                    {
                        continue;
                    }

                    var field = target.GetPropertyBySelectionId(selection.Id);

                    if (!CompleteMissingFields(field, policyResult))
                    {
                        if (selection.IsNonNull)
                        {
                            return false;
                        }

                        field.SetNullValue();
                    }
                }
                break;
        }

        return true;
    }

    private bool ShouldCompleteField(Selection selection, PolicyEvaluationResult policyResult)
        => !selection.IsInternal
            && !selection.Field.IsIntrospectionField
            && _store.IsSelectionActive(selection)
            && !(selection.HasPolicies && policyResult.IsDenied(selection));

    private void CollectMissingSharedFields(
        CompositeResultElement target,
        ResultSelectionSet selections,
        PolicyEvaluationResult policyResult,
        bool hasSourceError)
    {
        if (target.ValueKind is JsonValueKind.Undefined)
        {
            if (hasSourceError)
            {
                _missingFields.Cover(target);
            }

            if (!target.IsNullable)
            {
                _missingFields.Require(target);
            }
        }
        else if (target.ValueKind is JsonValueKind.Array)
        {
            foreach (var item in target.EnumerateArray())
            {
                CollectMissingSharedFields(item, selections, policyResult, hasSourceError);
            }
        }
        else if (target.ValueKind is JsonValueKind.Object && target.SelectionSet is { } selectionSet)
        {
            foreach (var selection in selectionSet.Selections)
            {
                if (!ShouldCompleteField(selection, policyResult)
                    || !selections.TryGetSelection(selection.ResponseName, selectionSet.Type, out var children))
                {
                    continue;
                }

                var field = target.GetPropertyBySelectionId(selection.Id);

                if (field.ValueKind is JsonValueKind.Undefined)
                {
                    _missingFields.Add(field, selection.IsNonNull, hasSourceError);
                }
                else if (children is not null)
                {
                    CollectMissingSharedFields(field, children, policyResult, hasSourceError);
                }
            }
        }
    }

    private void FinalizeInaccessibleRuntimeTypes(CompositeResultElement resultData)
    {
        if (!_store.Result.RequiresNullMarkerFinalization)
        {
            return;
        }

        Visit(resultData, isPublic: true);
        _store.Result.CompleteNullMarkerFinalization();

        static void Visit(CompositeResultElement current, bool isPublic)
        {
            if (!isPublic || current.IsNullOrInvalidated || current.IsNullMarker)
            {
                return;
            }

            switch (current.ValueKind)
            {
                case JsonValueKind.Object:
                    if (isPublic
                        && current.Type?.NamedType().IsAbstractType() == true
                        && current.SelectionSet?.Type is IInaccessibleProvider { IsInaccessible: true })
                    {
                        SetNullMarker(current);
                        return;
                    }

                    foreach (var property in current.EnumerateObject())
                    {
                        Visit(property.Value, !property.Value.IsInternal);
                    }
                    break;

                case JsonValueKind.Array:
                    foreach (var element in current.EnumerateArray())
                    {
                        Visit(element, isPublic);
                    }
                    break;
            }
        }
    }

    private bool VisitDeniedSelections(
        CompositeResultElement current,
        PolicyEvaluationResult policyResult)
    {
        if (current.IsNullOrInvalidated || current.IsNullMarker)
        {
            return true;
        }

        switch (current.ValueKind)
        {
            case JsonValueKind.Object:
                if (current.SelectionSet is null)
                {
                    return true;
                }

                foreach (var property in current.EnumerateObject())
                {
                    var field = property.Value;

                    if (field.IsInternal || property.Selection is not { } selection)
                    {
                        continue;
                    }

                    var canExecutionContinue = selection.HasPolicies && policyResult.IsDenied(selection)
                        ? ApplyDenial(field, selection, policyResult)
                        : VisitDeniedSelections(field, policyResult);

                    if (!canExecutionContinue)
                    {
                        return false;
                    }

                    if (current.IsNullOrInvalidated)
                    {
                        return true;
                    }
                }

                return true;

            case JsonValueKind.Array:
                foreach (var element in current.EnumerateArray())
                {
                    if (!VisitDeniedSelections(element, policyResult))
                    {
                        return false;
                    }

                    if (current.IsNullOrInvalidated)
                    {
                        return true;
                    }
                }

                return true;

            default:
                return true;
        }
    }

    private bool ApplyDenial(
        CompositeResultElement field,
        Selection selection,
        PolicyEvaluationResult policyResult)
    {
        var path = field.Path;
        var error = policyResult.CreateError(selection, path);

        // A propagated null invalidates the parents of the field instead of nulling the field.
        if (_propagateNullValues && selection.IsNonNull)
        {
            return error is null || ApplyFieldError(field.Parent, selection, error, path);
        }

        field.SetNullValue();

        return error is null || ApplyFieldError(field, selection, error, path);
    }

    private static void SetNullMarker(CompositeResultElement result)
    {
        var current = result;

        while (!current.IsRoot && !current.IsNullable)
        {
            current = current.Parent;
        }

        current.SetNullMarker();
    }

    /// <summary>
    /// Invalidates the current result and its parents,
    /// until reaching a parent that can be set to <c>null</c>.
    /// </summary>
    /// <returns>
    /// <c>true</c>, if the null propagated up to the root.
    /// </returns>
    private static bool PropagateNullValues(CompositeResultElement result)
    {
        var current = result;

        do
        {
            if (current.IsNullable)
            {
                current.SetNullValue();
                return false;
            }

            current.Invalidate();
            current = current.Parent;
        } while (!current.IsNullOrInvalidated);

        return true;
    }

    private bool BuildResultForInvalidSource(
        SourceResultElementSnapshot source,
        CompositeResultElement target,
        ResultSelectionSet resultSelectionSet,
        ErrorTrie? errorTrie)
    {
        var sourceValueKind = source.ValueKind;

        // Other fetches can still provide a target that merges field results, so the fields this
        // fetch selected are completed once every fetch has written its data.
        if (sourceValueKind is JsonValueKind.Null
            && TryGetSelectionContext(target, out var parentSelection, out var type)
            && CanMergeFieldResults(target, parentSelection))
        {
            RecordSharedNull(target, parentSelection, type, resultSelectionSet, errorTrie);

            return true;
        }

        if (sourceValueKind is JsonValueKind.Null && errorTrie is null or { Count: 0, Error: null })
        {
            return CompleteNullSource(target, resultSelectionSet);
        }

        var targetKind = target.ValueKind;
        if (targetKind is JsonValueKind.Undefined && TryInitializeTargetObject(target))
        {
            targetKind = JsonValueKind.Object;
        }

        if (targetKind is JsonValueKind.Object
            && sourceValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            && errorTrie is { Count: > 0 } or { Error: not null }
            && target.GetObjectContext() is { SelectionSet.DeclaringSelection: not null } objectContext)
        {
            return CompleteFailedLookup(errorTrie, target, objectContext, resultSelectionSet);
        }

        if (errorTrie is { Count: > 0 } && targetKind is JsonValueKind.Object)
        {
            if (target.SelectionSet is { } selectionSet
                && errorTrie.Error is null
                && !ExplainsNull(errorTrie, selectionSet, resultSelectionSet))
            {
                return CompleteUnexplainedNull(target, errorTrie, selectionSet, resultSelectionSet);
            }

            var completed = target.SelectionSet is not { } fields
                || TryCompleteCollapsedObject(target, errorTrie, fields, resultSelectionSet);

            if (errorTrie.Error is { } directError)
            {
                AddFieldError(directError, target);
            }

            return completed
                ? CompleteErrorResult(target, resultSelectionSet)
                : !PropagateNullValues(target);
        }

        if (errorTrie is { Count: > 0 }
            && TryGetSelectionContext(target, out var selection, out var targetType))
        {
            ForwardSourceErrors(errorTrie, target, targetType, selection, resultSelectionSet);

            return !_propagateNullValues || target.IsNullable || !PropagateNullValues(target);
        }

        var error = errorTrie?.Error;

        if (error is not null && targetKind is JsonValueKind.Object)
        {
            string? onlyField = null;
            foreach (var name in resultSelectionSet.ResponseNames)
            {
                if (!target.TryGetProperty(name, out var field)
                    || field.Selection is not { IsInternal: false } selected
                    || selected.Field.IsIntrospectionField || !_store.IsSelectionActive(selected))
                {
                    continue;
                }

                if (onlyField is not null)
                {
                    onlyField = null;
                    break;
                }

                onlyField = name;
            }

            var path = GetErrorPath(target);
            ReportError(error, path.ForField(onlyField));

            return CompleteErrorResult(target, resultSelectionSet);
        }

        var fallbackError = error ??
            ErrorBuilder.New()
                .SetMessage("Unexpected Execution Error")
                .Build();

        if (targetKind is JsonValueKind.Undefined)
        {
            return BuildErrorResultForUndefinedTarget(
                target,
                resultSelectionSet,
                fallbackError,
                target.CompactPath);
        }

        return BuildErrorResult(target, resultSelectionSet, fallbackError, target.CompactPath);
    }

    private bool CompleteFailedLookup(
        ErrorTrie errorTrie,
        CompositeResultElement target,
        CompositeObjectContext objectContext,
        ResultSelectionSet resultSelectionSet)
    {
        var path = GetErrorPath(target);
        var objectType = objectContext.SelectionSet?.Type;
        var lookupError = errorTrie.Error;

        if (errorTrie.Count > 0)
        {
            foreach (var responseName in resultSelectionSet.ResponseNames)
            {
                if (!TryGetFieldErrorTrie(responseName, out var fieldErrorTrie))
                {
                    continue;
                }

                if (!objectContext.TryGetVisibleProperty(responseName, out var field, out var selection)
                    || selection.Field.IsIntrospectionField
                    || !resultSelectionSet.TryGetSelection(responseName, objectType, out var children))
                {
                    continue;
                }

                var fieldPath = path.ForField(responseName);

                if (fieldErrorTrie.Count > 0)
                {
                    var fieldType = path.IsComplete ? selection.Type : null;
                    var context = new ErrorPathContext(fieldPath, fieldType, selection, children, fieldPath);
                    ForwardSourceErrors(fieldErrorTrie, context);
                }
                else if (fieldErrorTrie.Error is { } fieldError)
                {
                    ReportError(fieldError, fieldPath);
                }

                if (ShouldPropagateFieldError(field, selection))
                {
                    return !PropagateNullValues(target);
                }

                if (errorTrie.Count == 1)
                {
                    lookupError ??= fieldErrorTrie.Error;
                }
            }
        }

        foreach (var responseName in resultSelectionSet.ResponseNames)
        {
            if (!objectContext.TryGetVisibleProperty(responseName, out var field, out var selection)
                || selection.Field.IsIntrospectionField
                || field.ValueKind is not JsonValueKind.Undefined
                || (errorTrie.Count > 0 && TryGetFieldErrorTrie(responseName, out _))
                || !resultSelectionSet.TryGetSelection(responseName, objectType, out _))
            {
                continue;
            }

            lookupError ??= errorTrie.FindFirstError();

            if (lookupError is not null)
            {
                ReportError(lookupError, path.ForField(responseName));
            }

            if (ShouldPropagateFieldError(field, selection))
            {
                return !PropagateNullValues(target);
            }
        }

        return true;

        bool TryGetFieldErrorTrie(string responseName, [NotNullWhen(true)] out ErrorTrie? fieldErrorTrie)
        {
            if (!resultSelectionSet.HasSourceResponseNameMappings)
            {
                return errorTrie.TryGetValue(responseName, out fieldErrorTrie);
            }

            foreach (var (segment, child) in errorTrie)
            {
                if (segment is string sourceName
                    && resultSelectionSet.GetResponseName(sourceName, objectType) == responseName)
                {
                    fieldErrorTrie = child;

                    return true;
                }
            }

            fieldErrorTrie = null;

            return false;
        }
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

    private bool BuildErrorResultForUndefinedTarget(
        CompositeResultElement target,
        ResultSelectionSet resultSelectionSet,
        IError error,
        CompactPath path)
    {
        var errorPath = GetErrorPath(path, target.Operation);

        if (!errorPath.IsComplete || resultSelectionSet.ResponseNames.IsEmpty)
        {
            ReportError(error, errorPath.PublicPrefix);

            return true;
        }

        foreach (var responseName in resultSelectionSet.ResponseNames)
        {
            if (IsVisibleForAnyType(target, resultSelectionSet, responseName))
            {
                ReportError(error, errorPath.ForField(responseName));
            }
        }

        return true;
    }

    /// <summary>
    /// Determines whether a field that <paramref name="resultSelectionSet"/> selects below the
    /// undefined <paramref name="target"/> is part of the response for any type the target
    /// can hold.
    /// </summary>
    private bool IsVisibleForAnyType(
        CompositeResultElement target,
        ResultSelectionSet resultSelectionSet,
        string responseName)
    {
        if (!TryGetSelectionContext(target, out var selection, out var type))
        {
            return true;
        }

        var namedType = type.NamedType();

        if (namedType is IObjectTypeDefinition objectType)
        {
            return IsVisible(objectType);
        }

        foreach (var possibleType in _schema.GetPossibleTypes(namedType, includeInaccessible: true))
        {
            if (IsVisible(possibleType))
            {
                return true;
            }
        }

        return false;

        bool IsVisible(IObjectTypeDefinition possibleType)
            => resultSelectionSet.TryGetSelection(responseName, possibleType, out _)
                && selection.GetSelectionSet(possibleType) is { } selectionSet
                && selectionSet.TryGetSelection(responseName, out var field)
                && !field.IsInternal
                && _store.IsSelectionActive(field);
    }

    /// <summary>
    /// Determines whether other fetches can provide <paramref name="target"/>, the value of
    /// <paramref name="selection"/>, so that a <c>null</c> source must not overwrite it. A target
    /// of an abstract type that already holds an object can also merge by its concrete type.
    /// </summary>
    private static bool CanMergeFieldResults(CompositeResultElement target, Selection selection)
    {
        if (selection.CanMergeFieldResults)
        {
            return true;
        }

        return selection.NamedType.IsAbstractType()
            && target.SelectionSet is { } selectionSet
            && selectionSet.Type.CanMergeFieldResults(selection.Field);
    }

    private bool IsDeferredSharedNull(CompositeResultElement field)
    {
        if (_sharedNulls is not null)
        {
            foreach (var contribution in _sharedNulls)
            {
                if (contribution.Target.Cursor == field.Cursor)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private void RecordSharedNull(
        CompositeResultElement target,
        Selection selection,
        IType type,
        ResultSelectionSet? selections,
        ErrorTrie? errors)
    {
        if (errors is null && (selections is null || HasOnlyNullableLeafContributions(selection, selections)))
        {
            return;
        }

        var directError = errors?.Error;

        if (errors is not null && (errors.Count > 0 || selections is null))
        {
            var errorPath = GetErrorPath(target);

            if (errors.Count > 0)
            {
                directError = ForwardDescendantErrors(errors, errorPath.ForSourceErrors(type, selection, selections));
            }

            if (selections is null && directError is not null)
            {
                ReportError(directError, errorPath.PublicPrefix);
            }
        }

        if (selections is not null)
        {
            (_sharedNulls ??= []).Add(
                new SharedNull(target, _store.Result.LayoutVersion, selections, directError, errors is { Count: > 0 }));
        }
    }

    private static bool HasOnlyNullableLeafContributions(Selection selection, ResultSelectionSet contribution)
    {
        if (selection.NamedType is not IObjectTypeDefinition objectType
            || selection.GetSelectionSet(objectType) is not { } fields)
        {
            return false;
        }

        if (fields.HasOnlyNullableLeafFields)
        {
            return true;
        }

        if (selection.Type.Kind is not TypeKind.Object || contribution.HasSourceResponseNameMappings)
        {
            return false;
        }

        foreach (var name in contribution.ResponseNames)
        {
            if (!fields.TryGetSelection(name, out var field) || field.IsInternal || field.IsNonNull || !field.IsLeaf)
            {
                return false;
            }
        }

        return true;
    }

    private bool ApplyFieldError(
        CompositeResultElement fieldResult,
        Selection selection,
        IError error,
        Path path)
    {
        ReportError(error, path);

        return !ShouldPropagateFieldError(fieldResult, selection) || !PropagateNullValues(fieldResult);
    }

    private bool ShouldPropagateFieldError(CompositeResultElement field, Selection selection)
    {
        if (selection.IsNonNull)
        {
            if (_propagateNullValues)
            {
                return true;
            }

            if (field.ValueKind is JsonValueKind.Undefined)
            {
                _missingFields.Cover(field);
            }
        }

        return false;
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
        var sourceValueKind = source.ValueKind;

        if (sourceValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return TryCompleteNullValue(
                sourceValueKind,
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
                    resultSelectionSet);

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

    private void ReportNonNullViolation(CompositeResultElement field)
    {
        var path = GetErrorPath(field).PublicPrefix;
        _store.AddError(_errorHandler.Handle(ErrorHelper.NonNullViolation(path)));
    }

    private void AddFieldError(IError error, CompositeResultElement target)
        => ReportError(error, GetErrorPath(target).PublicPrefix);

    private ClientErrorPath GetErrorPath(CompositeResultElement target)
        => GetErrorPath(target.CompactPath, target.Operation);

    private ClientErrorPath GetErrorPath(CompactPath compactPath, Operation operation)
    {
        var path = Path.Root;
        foreach (var segment in compactPath.Segments)
        {
            if (segment < 0)
            {
                path = path.Append(~segment);
                continue;
            }

            var selection = operation.GetSelectionById(segment);

            if (selection.IsInternal || !_store.IsSelectionActive(selection))
            {
                return new ClientErrorPath(path, IsComplete: false);
            }

            path = path.Append(selection.ResponseName);
        }

        return new ClientErrorPath(path, IsComplete: true);
    }

    private void ReportError(IError error, Path path)
        => _store.AddError(_errorHandler.Handle(error.WithPath(path)));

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

        if (target.ValueKind is JsonValueKind.Undefined)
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

        while (elements.MoveNext())
        {
            var success = targetEnumerator.MoveNext();
            Debug.Assert(success, "The lists must have the same size.");

            ErrorTrie? errorTrieForIndex = null;

            errorTrie?.TryGetValue(i, out errorTrieForIndex);

            var targetElement = targetEnumerator.Current;
            var elementSnapshot = elements.Current;
            var elementValueKind = elementSnapshot.ValueKind;
            if (elementValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                if ((!isNonNull || errorTrieForIndex is { Count: > 0 })
                    && CanMergeFieldResults(targetElement, selection))
                {
                    RecordSharedNull(targetElement, selection, elementType, resultSelectionSet, errorTrieForIndex);
                    goto TryCompleteList_MoveNext;
                }

                if (errorTrieForIndex is { Count: > 0 })
                {
                    ForwardSourceErrors(errorTrieForIndex, targetElement, elementType, selection, resultSelectionSet);
                }
                else if (errorTrieForIndex?.Error is { } elementError)
                {
                    AddFieldError(elementError, targetElement);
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
                AddFieldError(itemError, targetElement);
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
                        resultSelectionSet);
                    break;

                default:
                    listObjectSelectionSet ??= selection.GetSelectionSet(listObjectType!);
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
        var error = ErrorBuilder.New()
            .SetMessage("Cannot merge shared list results with different lengths.")
            .SetPath(target.CompactPath.ToPath(target.Operation))
            .Build();
        error = _errorHandler.Handle(error);
        _store.AddError(error);

        return !_propagateNullValues;
    }

    private void ForwardSourceErrors(
        ErrorTrie errors,
        CompositeResultElement target,
        IType? type,
        Selection selection,
        ResultSelectionSet? selections)
        => ForwardSourceErrors(errors, GetErrorPath(target).ForSourceErrors(type, selection, selections));

    private void ForwardSourceErrors(ErrorTrie errors, ErrorPathContext context)
    {
        if (ForwardDescendantErrors(errors, context) is { } directError)
        {
            ReportError(directError, context.Path);
        }
    }

    // Reports descendants through the error that nulls each nullable ancestor.
    // Returns the direct error if it was reached in the source's reported order.
    private IError? ForwardDescendantErrors(ErrorTrie errors, ErrorPathContext context)
    {
        var node = errors;
        var paths = new ErrorPathCandidates(context);
        HashSet<Path>? nulled = null;
        IError? directError = null;

        while (node.Count == 1 && node.Error is null)
        {
            var child = node.GetEnumerator();
            child.MoveNext();
            paths = MapErrorPathSegment(paths, child.Current.Key);
            node = child.Current.Value;
        }

        if (node.Count == 0)
        {
            Report(node, paths);

            return directError;
        }

        var pending = new PriorityQueue<SourceErrorVisit, int>();
        QueueSourceErrors(node, paths);

        while (pending.TryDequeue(out var visit, out _))
        {
            if (nulled is not null && IsBelowNulledPath(visit.Paths.First.Path, nulled))
            {
                continue;
            }

            if (!visit.IsError && visit.Node.Count > 0)
            {
                QueueSourceErrors(visit.Node, visit.Paths);
            }
            else if (!Report(visit.Node, visit.Paths))
            {
                break;
            }
        }

        return directError;

        bool Report(ErrorTrie current, ErrorPathCandidates candidates)
        {
            var field = candidates.First;

            if (current.Error is not { } error)
            {
                return true;
            }

            if (current == errors)
            {
                directError = error;
            }
            else if (field.Type is not null
                || ((errors.Error is null || !context.Path.Equals(field.Path))
                    && !HasReportedErrorAt(field.Path, _store.Errors?.Count ?? 0)))
            {
                ReportError(error, field.Path);
            }

            if (candidates.GetPropagationBoundary() is { } boundary)
            {
                if (boundary.Equals(context.Path))
                {
                    return false;
                }

                (nulled ??= []).Add(boundary);
            }

            return true;
        }

        void QueueSourceErrors(
            ErrorTrie node,
            ErrorPathCandidates paths)
        {
            if (node.Error is not null)
            {
                pending.Enqueue(new SourceErrorVisit(node, paths, IsError: true), node.ErrorIndex);
            }

            foreach (var (segment, child) in node)
            {
                var mapped = MapErrorPathSegment(paths, segment);
                pending.Enqueue(new SourceErrorVisit(child, mapped, IsError: false), child.FirstErrorIndex);
            }
        }

        static bool IsBelowNulledPath(Path path, HashSet<Path> nulled)
        {
            while (!path.IsRoot)
            {
                if (nulled.Contains(path))
                {
                    return true;
                }

                path = path.Parent;
            }

            return false;
        }
    }

    private ErrorPathCandidates MapErrorPathSegment(
        ErrorPathCandidates parents,
        object segment)
    {
        ErrorPathCandidates mapped = default;
        AddMatches(parents.First);

        if (parents.Others is not null)
        {
            foreach (var parent in parents.Others)
            {
                AddMatches(parent);
            }
        }

        // An unmapped source suffix is reported on its deepest public client selection.
        return mapped.First.Type is null
            ? new ErrorPathCandidates(parents.First with { Type = null })
            : mapped;

        void AddMatches(ErrorPathContext parent)
        {
            var type = parent.Type?.NullableType();

            if (type is ListType list && segment is int index)
            {
                mapped.Add(
                    parent.Child(parent.Path.Append(index), list.ElementType, parent.Selection, parent.Selections));
            }
            else if (type is ITypeDefinition namedType && namedType.IsCompositeType() && segment is string sourceName)
            {
                foreach (var possibleType in _schema.GetPossibleTypes(namedType))
                {
                    var name = parent.Selections?.GetResponseName(sourceName, possibleType) ?? sourceName;

                    if (parent.Selection.GetSelectionSet(possibleType) is { } selectionSet
                        && selectionSet.TryGetSelection(name, out var field)
                        && !field.IsInternal && _store.IsSelectionActive(field))
                    {
                        var children = parent.Selections?.TryGetChild(name, possibleType);
                        mapped.Add(parent.Child(parent.Path.Append(name), field.Type, field, children));
                    }
                }
            }
        }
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
            preparedSelectionSet: null);
    }

    private bool TryCompleteObjectValue(
        SourceResultElementSnapshot source,
        CompositeResultElement target,
        ErrorTrie? errorTrie,
        Selection parentSelection,
        IComplexTypeDefinition objectType,
        int depth,
        ResultSelectionSet? resultSelectionSet,
        SelectionSet? preparedSelectionSet)
    {
        AssertDepthAllowed(ref depth);

        if (target.IsNullOrInvalidated && errorTrie is null or { Count: 0 })
        {
            return true;
        }

        // if the property value is yet undefined we need to initialize it
        // with the current selection set.
        if (errorTrie?.Error is { } lookupError)
        {
            AddFieldError(lookupError, target);
        }

        if (!target.TryGetObjectContext(out var objectContext))
        {
            var objectSelectionSet = preparedSelectionSet
                ?? parentSelection.GetSelectionSet(objectType)
                ?? throw new InvalidOperationException(
                    "Cannot initialize a result object without a selection set.");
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
            else if (!objectContext.TryGetProperty(properties.Name, out targetProperty, out selection))
            {
                continue;
            }

            var propertyValueSnapshot = properties.Value;
            var propertyValueKind = propertyValueSnapshot.ValueKind;

            if (errorTrie is null)
            {
                // Fast path: when there are no errors and the source value is a
                // scalar (string, number, bool) we can set it directly without
                // going through the full TryCompleteValue type-dispatch chain.
                if (propertyValueKind.IsScalarValue())
                {
                    if (propertyValueKind is JsonValueKind.String && selection.IsEnumValue)
                    {
                        CompleteEnumValue(
                            propertyValueSnapshot,
                            targetProperty,
                            Unsafe.As<FusionEnumTypeDefinition>(selection.NamedType));
                        continue;
                    }

                    targetProperty.SetLeafValue(propertyValueSnapshot);
                    continue;
                }

                if (propertyValueKind is JsonValueKind.Object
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
                        preparedSelectionSet: null))
                    {
                        return TryCompleteNullContainer(target);
                    }

                    continue;
                }

                if (propertyValueKind is JsonValueKind.Array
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
                        resultSelectionSet?.TryGetChild(selection.ResponseName, objectType)))
                    {
                        return TryCompleteNullContainer(target);
                    }

                    continue;
                }
            }

            ErrorTrie? errorTrieForResponseName = null;
            errorTrie?.TryGetValue(selection.ResponseName, out errorTrieForResponseName);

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
    /// Completes field errors from a subgraph that returned null for the entire object.
    /// </summary>
    private bool TryCompleteCollapsedObject(
        CompositeResultElement target,
        ErrorTrie errors,
        SelectionSet fields,
        ResultSelectionSet resultSelectionSet)
    {
        foreach (var selection in fields.Selections)
        {
            if (selection.IsInternal || !_store.IsSelectionActive(selection))
            {
                continue;
            }

            var responseName = selection.ResponseName;
            var sourceName = resultSelectionSet.HasSourceResponseNameMappings
                && resultSelectionSet.TryMapResponseName(responseName, fields.Type, out var mapping)
                    ? mapping.SourceResponseName
                    : responseName;

            if (errors.TryGetValue(sourceName, out var fieldErrors)
                && !TryCompleteNullValue(
                    JsonValueKind.Undefined,
                    target.GetPropertyBySelectionId(selection.Id),
                    fieldErrors,
                    selection,
                    resultSelectionSet.TryGetChild(responseName, fields.Type)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Completes an object that a source returned as <c>null</c> with errors that do not explain
    /// the <c>null</c>. The first error is reported at each field that no other fetch provides,
    /// and a field that other fetches can provide keeps the errors reported below it.
    /// </summary>
    /// <returns>
    /// <c>true</c>, if the execution can continue.
    /// <c>false</c>, if the execution needs to be halted.
    /// </returns>
    private bool CompleteUnexplainedNull(
        CompositeResultElement target,
        ErrorTrie errors,
        SelectionSet fields,
        ResultSelectionSet resultSelectionSet)
    {
        var error = errors.FindFirstError()!;
        var errorPath = GetErrorPath(target);

        foreach (var responseName in resultSelectionSet.ResponseNames)
        {
            if (!target.TryGetProperty(responseName, out var field)
                || field.IsInternal
                || field.IsExcluded
                || field.Selection is not { } selection
                || !resultSelectionSet.TryGetSelection(responseName, fields.Type, out var children))
            {
                continue;
            }

            if (!CanMergeFieldResults(field, selection))
            {
                ReportError(error, errorPath.ForField(responseName));
                continue;
            }

            var sourceName = resultSelectionSet.HasSourceResponseNameMappings
                && resultSelectionSet.TryMapResponseName(responseName, fields.Type, out var mapping)
                    ? mapping.SourceResponseName
                    : responseName;

            if (errors.TryGetValue(sourceName, out var fieldErrors)
                && !TryCompleteNullValue(
                    JsonValueKind.Undefined,
                    field,
                    fieldErrors,
                    selection,
                    children))
            {
                return !PropagateNullValues(target);
            }
        }

        return CompleteErrorResult(target, resultSelectionSet);
    }

    /// <summary>
    /// Determines whether the errors below an object that a source returned as <c>null</c>
    /// explain the <c>null</c>, because one of them nulled a non-null field of the object.
    /// </summary>
    private bool ExplainsNull(
        ErrorTrie errors,
        SelectionSet fields,
        ResultSelectionSet? resultSelectionSet)
    {
        foreach (var (segment, child) in errors)
        {
            if (segment is not string sourceName)
            {
                continue;
            }

            var responseName = resultSelectionSet?.GetResponseName(sourceName, fields.Type)
                ?? sourceName;

            if (fields.TryGetSelection(responseName, out var selection)
                && selection.Type is NonNullType nonNullType
                && NullsValue(
                    child,
                    nonNullType.NullableType,
                    selection,
                    resultSelectionSet?.TryGetChild(responseName, fields.Type)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Determines whether the errors at or below a value of <paramref name="type"/> null the value.
    /// </summary>
    private bool NullsValue(
        ErrorTrie errors,
        IType type,
        Selection selection,
        ResultSelectionSet? resultSelectionSet)
    {
        if (errors.Error is not null)
        {
            return true;
        }

        if (type is ListType listType)
        {
            if (listType.ElementType is not NonNullType elementType)
            {
                return false;
            }

            foreach (var (segment, child) in errors)
            {
                if (segment is int
                    && NullsValue(child, elementType.NullableType, selection, resultSelectionSet))
                {
                    return true;
                }
            }

            return false;
        }

        if (type is not ITypeDefinition namedType || !namedType.IsCompositeType())
        {
            return false;
        }

        foreach (var possibleType in _schema.GetPossibleTypes(namedType))
        {
            if (selection.GetSelectionSet(possibleType) is { } selectionSet
                && ExplainsNull(errors, selectionSet, resultSelectionSet))
            {
                return true;
            }
        }

        return false;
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
            var propertyValueKind = propertyValueSnapshot.ValueKind;

            if (errorTrie is null && propertyValueKind.IsScalarValue())
            {
                if (propertyValueKind is JsonValueKind.String && selection.IsEnumValue)
                {
                    CompleteEnumValue(
                        propertyValueSnapshot,
                        targetProperty,
                        Unsafe.As<FusionEnumTypeDefinition>(selection.NamedType));
                    continue;
                }

                targetProperty.SetLeafValue(propertyValueSnapshot);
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
        ResultSelectionSet? resultSelectionSet)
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
            preparedSelectionSet: null);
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

    private readonly record struct SharedNull(
        CompositeResultElement Target,
        int LayoutVersion,
        ResultSelectionSet Selections,
        IError? DirectError,
        bool HasDescendants);

    private struct MissingFields
    {
        private const int MaxRetainedCoveredFields = 256;

        private List<CompositeResultElement>? _coveredFields;
        private HashSet<CompactPath>? _covered;
        private HashSet<CompositeResultDocument.Cursor>? _pending;
        private CompositeResultElement _first;
        private int _count;

        public void Reset()
        {
            if (_coveredFields is { Capacity: > MaxRetainedCoveredFields })
            {
                _coveredFields = null;
            }

            _coveredFields?.Clear();
            _covered = null;
            _pending = null;
            _first = default;
            _count = 0;
        }

        public void BeginContribution() => _count = 0;

        public void Cover(CompositeResultElement field) => (_coveredFields ??= []).Add(field);

        public bool HasSourceError(CompositeResultElement field)
        {
            if (_coveredFields is { Count: > 0 } coveredFields)
            {
                var covered = _covered ??= [];

                foreach (var coveredField in coveredFields)
                {
                    covered.Add(coveredField.CompactPath);
                }

                coveredFields.Clear();
            }

            return _covered?.Contains(field.CompactPath) == true;
        }

        public void Require(CompositeResultElement field)
        {
            var pending = _pending ??= [];

            while (pending.Add(field.Cursor) && !field.IsRoot)
            {
                field = field.Parent;
            }
        }

        public readonly bool NeedsCompletion(CompositeResultElement field) => _pending?.Contains(field.Cursor) == true;

        public void Add(CompositeResultElement field, bool isRequired, bool hasSourceError)
        {
            if (_count++ == 0)
            {
                _first = field;
            }

            if (isRequired)
            {
                Require(field);

                if (hasSourceError)
                {
                    Cover(field);
                }
            }
        }

        public readonly CompositeResultElement? OnlyMissingField => _count == 1 ? _first : null;
    }

    private Path ResolveDirectErrorPath(CompositeResultElement target, bool hasDescendants, int sourceErrorCount)
    {
        if (!hasDescendants && _missingFields.OnlyMissingField is { } onlyField)
        {
            var child = GetErrorPath(onlyField).PublicPrefix;

            if (!HasReportedErrorAt(child, sourceErrorCount))
            {
                return child;
            }
        }

        return GetErrorPath(target).PublicPrefix;
    }

    private bool HasReportedErrorAt(Path path, int count)
    {
        if (_store.Errors is { } errors)
        {
            for (var i = 0; i < count; i++)
            {
                if (path.Equals(errors[i].Path))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private readonly record struct ClientErrorPath(Path PublicPrefix, bool IsComplete)
    {
        public Path ResolveDescendant(Path descendant) => IsComplete ? descendant : PublicPrefix;

        public Path ForField(string? name) => IsComplete && name is not null ? PublicPrefix.Append(name) : PublicPrefix;

        public ErrorPathContext ForSourceErrors(IType? type, Selection selection, ResultSelectionSet? selections)
            => new(PublicPrefix, IsComplete ? type : null, selection, selections, PublicPrefix);
    }

    private readonly record struct ErrorPathContext(
        Path Path,
        IType? Type,
        Selection Selection,
        ResultSelectionSet? Selections,
        Path NullableBoundary)
    {
        public ErrorPathContext Child(Path path, IType type, Selection selection, ResultSelectionSet? selections)
            => new(path, type, selection, selections, type is NonNullType ? NullableBoundary : path);
    }

    private struct ErrorPathCandidates(ErrorPathContext first)
    {
        public ErrorPathContext First = first;
        public List<ErrorPathContext>? Others;

        public readonly Path? GetPropagationBoundary()
        {
            if (First.Type is not NonNullType)
            {
                return null;
            }

            var boundary = First.NullableBoundary;

            if (Others is not null)
            {
                foreach (var candidate in Others)
                {
                    if (candidate.Type is not NonNullType || !First.Path.Equals(candidate.Path))
                    {
                        return null;
                    }

                    if (candidate.NullableBoundary.Length > boundary.Length)
                    {
                        boundary = candidate.NullableBoundary;
                    }
                }
            }

            return boundary;
        }

        public void Add(ErrorPathContext candidate)
        {
            if (First.Type is null)
            {
                First = candidate;
            }
            else if (candidate != First && (Others is null || !Others.Contains(candidate)))
            {
                (Others ??= []).Add(candidate);
            }
        }
    }

    private readonly record struct SourceErrorVisit(ErrorTrie Node, ErrorPathCandidates Paths, bool IsError);
}

file static class ValueCompletionExtensions
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsScalarValue(this JsonValueKind valueKind)
        => valueKind is JsonValueKind.String or JsonValueKind.Number
            or JsonValueKind.True or JsonValueKind.False;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static IType ElementType(this IType type)
        => type switch
        {
            ListType listType => listType.ElementType,
            NonNullType { NullableType: ListType listType } => listType.ElementType,
            _ => throw new ArgumentException($"The type '{type}' is not a list type.", nameof(type))
        };
}
