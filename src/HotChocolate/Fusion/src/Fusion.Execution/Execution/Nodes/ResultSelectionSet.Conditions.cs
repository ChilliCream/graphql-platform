using HotChocolate.Fusion.Types;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Execution.Nodes;

internal sealed partial class ResultSelectionSet
{
    private Dictionary<string, ConditionalChild>? BuildConditionalChildren(SelectionMerger merger)
    {
        Dictionary<string, ConditionalChild>? children = null;
        Collect(this, null, null);

        if (children is not null)
        {
            foreach (var child in children.Values)
            {
                child.Complete(merger);
            }
        }

        return children;

        void Collect(ResultSelectionSet set, Condition? condition, IObjectTypeDefinition? concrete)
        {
            foreach (var selection in set._selections)
            {
                if (selection.Child is not { } child)
                {
                    continue;
                }

                children ??= new(StringComparer.Ordinal);
                if (!children.TryGetValue(selection.ResponseName, out var entry))
                {
                    entry = new ConditionalChild();
                    children.Add(selection.ResponseName, entry);
                }

                entry.Add(merger, concrete, condition, child);
            }

            foreach (var fragment in set._fragments)
            {
                if (fragment.TypeCondition is not { } type)
                {
                    Collect(fragment.Body, condition, concrete);
                }
                else if (concrete is not null)
                {
                    if (type.IsAssignableFrom(concrete))
                    {
                        Collect(fragment.Body, null, concrete);
                    }
                }
                else if (type is IObjectTypeDefinition objectType)
                {
                    if (condition?.Matches(objectType) != false)
                    {
                        Collect(fragment.Body, null, objectType);
                    }
                }
                else
                {
                    Collect(fragment.Body, new Condition(type, condition), null);
                }
            }
        }
    }

    private sealed record Condition(ITypeDefinition Type, Condition? Parent)
    {
        public bool Matches(IComplexTypeDefinition type)
            => Type.IsAssignableFrom(type) && Parent?.Matches(type) != false;
    }

    private sealed class ConditionalChild
    {
        private readonly Branch _root = new();
        private Dictionary<IObjectTypeDefinition, ResultSelectionSet>? _concrete;
        private List<(Condition? Condition, ResultSelectionSet Child)>? _common;

        public ResultSelectionSet? Resolve(IComplexTypeDefinition type)
        {
            if (_concrete is not null
                && type is IObjectTypeDefinition concrete
                && _concrete.TryGetValue(concrete, out var child))
            {
                return child;
            }

            var branch = _root;
            while (branch?.Condition is { } condition)
            {
                branch = condition.Matches(type) ? branch.Match : branch.Skip;
            }

            return branch?.Child;
        }

        public void Add(
            SelectionMerger merger,
            IObjectTypeDefinition? concrete,
            Condition? condition,
            ResultSelectionSet child)
        {
            // Only explicit object fragments have individual entries.
            if (concrete is not null)
            {
                _concrete ??= [];
                if (!_concrete.TryGetValue(concrete, out var previous) && _common is not null)
                {
                    previous = MergeCommon(merger, concrete);
                }

                _concrete[concrete] = merger.Merge(previous, child);
                return;
            }

            _common ??= [];
            _common.Add((condition, child));
            if (_concrete is not null)
            {
                foreach (var (type, previous) in _concrete)
                {
                    if (condition?.Matches(type) != false)
                    {
                        _concrete[type] = merger.Merge(previous, child);
                    }
                }
            }
        }

        public void Complete(SelectionMerger merger)
        {
            if (_common is null)
            {
                return;
            }

            Condition? first = null;
            foreach (var (condition, _) in _common)
            {
                if (condition is null)
                {
                    continue;
                }

                first ??= condition;
                if (first != condition)
                {
                    CompileOverlappingConditions(merger);
                    _common = null;
                    return;
                }
            }

            if (first is null)
            {
                _root.Child = MergeCommon(merger, null);
            }
            else
            {
                _root.Condition = first;
                _root.Match = new Branch { Child = MergeCommon(merger, null) };
                _root.Skip = new Branch();
                foreach (var (condition, child) in _common)
                {
                    if (condition is null)
                    {
                        _root.Skip.Child = merger.Merge(_root.Skip.Child, child);
                    }
                }
            }

            _common = null;
        }

        // A null type selects every contribution on the matching side of a single condition.
        private ResultSelectionSet? MergeCommon(SelectionMerger merger, IComplexTypeDefinition? type)
        {
            ResultSelectionSet? result = null;
            foreach (var (condition, child) in _common!)
            {
                if (type is null || condition?.Matches(type) != false)
                {
                    result = merger.Merge(result, child);
                }
            }

            return result;
        }

        // Each path represents a combination of abstract fragments that occurs in the schema.
        // Opaque interface objects can still have an interface as their runtime type.
        private void CompileOverlappingConditions(SelectionMerger merger)
        {
            IEnumerable<ITypeDefinition> types = merger.Schema is FusionSchemaDefinition fusion
                ? fusion.Types.AsEnumerable(allowInaccessibleFields: true)
                : merger.Schema!.Types;

            foreach (var candidate in types)
            {
                if (candidate is not IComplexTypeDefinition type)
                {
                    continue;
                }

                var branch = _root;
                foreach (var (condition, _) in _common!)
                {
                    if (condition is not null)
                    {
                        branch.Condition = condition;
                        branch = condition.Matches(type)
                            ? branch.Match ??= new Branch()
                            : branch.Skip ??= new Branch();
                    }
                }

                branch.Child ??= MergeCommon(merger, type);
            }
        }

        private sealed class Branch
        {
            public Condition? Condition;
            public Branch? Match;
            public Branch? Skip;
            public ResultSelectionSet? Child;
        }
    }
}
