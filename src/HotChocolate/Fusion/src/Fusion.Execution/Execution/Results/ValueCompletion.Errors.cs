using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Execution.Results;

internal sealed partial class ValueCompletion
{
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

        return CompleteFailedFields(target, resultSelectionSet, error, errorPath);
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
        if (target.IsNullOrInvalidated)
        {
            return true;
        }

        return CompleteFailedFields(target, resultSelectionSet, null, default);
    }

    // All selected fields report their errors before the first non-null violation propagates.
    private bool CompleteFailedFields(
        CompositeResultElement target,
        ResultSelectionSet resultSelectionSet,
        IError? error,
        ClientErrorPath errorPath)
    {
        var objectType = target.SelectionSet?.Type;
        CompositeResultElement? violation = null;

        foreach (var responseName in resultSelectionSet.ResponseNames)
        {
            if (!target.TryGetProperty(responseName, out var field)
                || field.IsInternal
                || field.IsExcluded
                || field.Selection is not { } selection
                || selection.Field.IsIntrospectionField
                || !resultSelectionSet.TryGetSelection(responseName, objectType, out var children))
            {
                continue;
            }

            if (error is not null)
            {
                if (TryDeferFailedField(field, selection, children, error))
                {
                    continue;
                }

                ReportError(error, errorPath.ForField(responseName));
            }

            if (violation.HasValue
                || !selection.IsNonNull
                || field.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)
                || (HasPendingSharedNulls && CanMergeFieldResults(field, selection) && IsDeferredSharedNull(field)))
            {
                continue;
            }

            if (!_propagateNullValues)
            {
                _missingFields.Cover(field);
            }
            else if (error is null)
            {
                return !PropagateNullValues(field);
            }
            else
            {
                violation = field;
            }
        }

        return !violation.HasValue || !PropagateNullValues(violation.Value);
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

        var fallbackError = error ?? ErrorHelper.UnexpectedExecutionError();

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

                if (!TryDeferFailedField(field, selection, children, error: null)
                    && ShouldPropagateFieldError(field, selection))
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
                || (errorTrie.Count > 0 && TryGetFieldErrorTrie(responseName, out _))
                || !resultSelectionSet.TryGetSelection(responseName, objectType, out var children))
            {
                continue;
            }

            lookupError ??= errorTrie.FindFirstReportedError();

            if (TryDeferFailedField(field, selection, children, lookupError)
                || field.ValueKind is not JsonValueKind.Undefined)
            {
                continue;
            }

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

    private void ReportNonNullViolation(CompositeResultElement field)
    {
        var path = GetErrorPath(field).PublicPrefix;
        _store.AddError(_errorHandler.Handle(ErrorHelper.NonNullViolation(path)));
    }

    private void AddFieldError(IError error, CompositeResultElement target)
        => ReportError(error, GetErrorPath(target).PublicPrefix);

    private void ReportError(IError error, Path path)
        => _store.AddError(_errorHandler.Handle(error.WithPath(path)));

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
        var error = errors.FindFirstReportedError()!;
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
}
