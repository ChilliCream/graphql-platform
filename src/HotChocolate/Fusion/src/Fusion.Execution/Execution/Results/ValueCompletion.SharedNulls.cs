using System.Text.Json;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Execution.Results;

internal sealed partial class ValueCompletion
{
    private const int MaxRetainedSharedNulls = 256;
    private List<SharedNullGroup>? _sharedNullGroups;
    private CompositeResultDocument.Cursor[] _sharedNullTargets = [];
    private int _sharedNullTargetCount;
    private MissingFields _missingFields;

    private void ResetSharedNulls()
    {
        if (_sharedNullTargets.Length > MaxRetainedSharedNulls)
        {
            FetchResultStore.ReturnPooled(ref _sharedNullTargets);
        }

        _sharedNullTargetCount = 0;

        if (_sharedNullGroups is { Capacity: > MaxRetainedSharedNulls })
        {
            _sharedNullGroups = null;
        }

        _sharedNullGroups?.Clear();
        HasPendingSharedErrors = false;
        _missingFields.Reset();
    }

    internal bool HasPendingSharedErrors { get; private set; }

    internal bool HasPendingSharedNulls => _sharedNullGroups is { Count: > 0 };

    private void ReconcileSharedNulls(PolicyEvaluationResult policyResult)
    {
        var sourceErrorCount = _store.Errors?.Count ?? 0;
        HashSet<Path>? reportedParentErrors = null;
        var groups = _sharedNullGroups!;
        var result = _store.Result;

        for (var i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            var end = i + 1 < groups.Count ? groups[i + 1].Start : _sharedNullTargetCount;
            var current = group.LayoutVersion == result.LayoutVersion;

            for (var j = group.Start; j < end; j++)
            {
                var recordedTarget = new CompositeResultElement(result, _sharedNullTargets[j]);
                var target = recordedTarget;

                if (current && group.CanSkipUndefined && target.ValueKind is JsonValueKind.Undefined)
                {
                    continue;
                }

                _missingFields.BeginContribution();

                if (current || _store.TryGetResult(recordedTarget.CompactPath, out target))
                {
                    CollectMissingSharedFields(target, group.Selections, policyResult, group.HasError);
                }

                if (group.DirectError is { } error)
                {
                    var path = ResolveDirectErrorPath(
                        recordedTarget, group.HasFieldErrors, sourceErrorCount);

                    if (groups.Count == 1 || (reportedParentErrors ??= []).Add(path))
                    {
                        ReportError(error, path);
                    }
                }
            }
        }

        _sharedNullTargetCount = 0;
        groups.Clear();
        HasPendingSharedErrors = false;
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

    /// <summary>
    /// Determines whether other fetches can provide <paramref name="target"/>, the value of
    /// <paramref name="selection"/>, so that a <c>null</c> source must not overwrite it. A target
    /// of an abstract type can merge by any possible type until its concrete type is known.
    /// </summary>
    private bool CanMergeFieldResults(CompositeResultElement target, Selection selection)
    {
        if (selection.CanMergeFieldResults)
        {
            return true;
        }

        if (!selection.NamedType.IsAbstractType())
        {
            return false;
        }

        return target.SelectionSet is { Type.Kind: TypeKind.Object } selectionSet
            ? selectionSet.Type.CanMergeFieldResults(selection.Field)
            : selection.NamedType.CanMergePossibleTypeResults(selection.Field, _schema);
    }

    private bool TryDeferFailedField(
        CompositeResultElement field,
        Selection selection,
        ResultSelectionSet? children,
        IError? error)
    {
        if (children is null || !CanMergeFieldResults(field, selection))
        {
            return false;
        }

        AddSharedNull(field, children, error, hasFieldErrors: true);
        return true;
    }

    private bool IsDeferredSharedNull(CompositeResultElement field)
        => _sharedNullTargets.AsSpan(0, _sharedNullTargetCount).Contains(field.Cursor);

    private void AddSharedNullTarget(CompositeResultDocument.Cursor cursor)
    {
        if (_sharedNullTargetCount == _sharedNullTargets.Length)
        {
            FetchResultStore.EnsureLength(
                ref _sharedNullTargets, _sharedNullTargetCount + 1, _sharedNullTargetCount);
        }

        _sharedNullTargets[_sharedNullTargetCount++] = cursor;
    }

    private void RecordSharedNull(
        CompositeResultElement target,
        Selection selection,
        IType type,
        ResultSelectionSet? selections,
        ErrorTrie? errors)
    {
        if (errors is not null)
        {
            RecordSharedNullWithErrors(target, selection, type, selections, errors);
        }
        else if (selections is not null && !selections.HasOnlyNullableLeafContributions(selection))
        {
            AddSharedNull(target, selections, null, false);
        }
    }

    private void RecordNullableSharedField(
        CompositeResultElement target,
        Selection selection,
        ResultSelectionSet parent)
    {
        if (parent.GetSharedNullContribution(selection) is not { } children)
        {
            return;
        }

        var version = _store.Result.LayoutVersion;
        var groups = _sharedNullGroups ??= [];
        if (groups.Count == 0 || !groups[^1].CanAppend(children, version))
        {
            groups.Add(new SharedNullGroup(
                _sharedNullTargetCount, version, children, CanSkipUndefined: true, null, false));
        }

        AddSharedNullTarget(target.Cursor);
    }

    private void AddSharedNull(
        CompositeResultElement target,
        ResultSelectionSet selections,
        IError? directError,
        bool hasFieldErrors)
    {
        HasPendingSharedErrors |= directError is not null || hasFieldErrors;
        (_sharedNullGroups ??= []).Add(new SharedNullGroup(
            _sharedNullTargetCount,
            _store.Result.LayoutVersion,
            selections,
            CanSkipUndefined: false,
            directError,
            hasFieldErrors));
        AddSharedNullTarget(target.Cursor);
    }

    private void RecordSharedNullWithErrors(
        CompositeResultElement target,
        Selection selection,
        IType type,
        ResultSelectionSet? selections,
        ErrorTrie errors)
    {
        var directError = errors.Error;

        if (errors.Count > 0 || selections is null)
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
            AddSharedNull(target, selections, directError, errors.Count > 0);
        }
    }

    // Each group owns the targets from Start up to the next group. An error has its own group.
    private readonly record struct SharedNullGroup(
        int Start,
        int LayoutVersion,
        ResultSelectionSet Selections,
        bool CanSkipUndefined,
        IError? DirectError,
        bool HasFieldErrors)
    {
        public bool HasError => DirectError is not null || HasFieldErrors;

        public bool CanAppend(ResultSelectionSet contribution, int version)
            => CanSkipUndefined && Selections == contribution && LayoutVersion == version;
    }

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

    private Path ResolveDirectErrorPath(
        CompositeResultElement target,
        bool hasFieldErrors,
        int sourceErrorCount)
    {
        if (!hasFieldErrors && _missingFields.OnlyMissingField is { } onlyField)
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
}
