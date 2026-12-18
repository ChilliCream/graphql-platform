using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Execution.Results;

internal sealed partial class ValueCompletion
{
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
            if (child.Current.Value is { Count: 0, Error: { } error }
                && paths.Others is null
                && child.Current.Key is string sourceName
                && paths.First.Type?.NullableType() is FusionObjectTypeDefinition objectType
                && GetVisibleErrorField(paths.First, sourceName, objectType) is { } field)
            {
                ReportError(error, paths.First.Path.Append(field.ResponseName));
                return null;
            }

            paths = MapErrorPathSegment(paths, child.Current.Key);
            node = child.Current.Value;
        }

        if (node.Count == 0)
        {
            Report(node, paths, checkPropagation: false);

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
            else if (!Report(visit.Node, visit.Paths, checkPropagation: true))
            {
                break;
            }
        }

        return directError;

        bool Report(ErrorTrie current, ErrorPathCandidates candidates, bool checkPropagation)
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

            if (checkPropagation && candidates.GetPropagationBoundary() is { } boundary)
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
            else if (segment is string name && type is FusionObjectTypeDefinition objectType)
            {
                AddField(parent, name, objectType);
            }
            else if (segment is string sourceName && type is ITypeDefinition namedType && namedType.IsAbstractType())
            {
                foreach (var possibleType in _schema.GetPossibleTypes(namedType))
                {
                    AddField(parent, sourceName, possibleType);
                }
            }
        }

        void AddField(ErrorPathContext parent, string sourceName, FusionObjectTypeDefinition objectType)
        {
            if (GetVisibleErrorField(parent, sourceName, objectType) is { } field)
            {
                var name = field.ResponseName;
                var children = field.IsLeaf ? null : parent.Selections?.TryGetChild(name, objectType);
                mapped.Add(parent.Child(parent.Path.Append(name), field.Type, field, children));
            }
        }
    }

    private Selection? GetVisibleErrorField(
        ErrorPathContext parent,
        string sourceName,
        FusionObjectTypeDefinition objectType)
    {
        var name = parent.Selections?.GetResponseName(sourceName, objectType) ?? sourceName;
        return parent.Selection.GetSelectionSet(objectType) is { } selectionSet
            && selectionSet.TryGetSelection(name, out var field)
            && !field.IsInternal
            && _store.IsSelectionActive(field)
                ? field
                : null;
    }

    private readonly record struct ClientErrorPath(Path PublicPrefix, bool IsComplete)
    {
        public Path ResolveDescendant(Path descendant) => IsComplete ? descendant : PublicPrefix;

        public Path ForField(string? name) => IsComplete && name is not null ? PublicPrefix.Append(name) : PublicPrefix;

        public ClientErrorPath ForIndex(int index)
            => IsComplete ? new ClientErrorPath(PublicPrefix.Append(index), true) : this;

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
