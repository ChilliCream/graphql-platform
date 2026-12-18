using System.Buffers;
using HotChocolate.Fusion.Types;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Execution.Nodes;

internal sealed partial class ResultSelectionSet
{
    private static int GetIndex(ITypeDefinition condition)
        => condition switch
        {
            FusionInterfaceTypeDefinition contract => contract.AbstractTypeIndex,
            FusionUnionTypeDefinition union => union.AbstractTypeIndex,
            _ => -1
        };

    /// <summary>
    /// Groups schema memberships by the type conditions used at this selection level.
    /// </summary>
    private sealed class AbstractLookups
    {
        private readonly ResultSelectionLookup[]? _byId;
        private readonly ulong[][]? _memberships;
        private readonly Branch? _root;

        public AbstractLookups(
            ResultSelectionSet set,
            ulong[][] memberships,
            Func<int, ResultSelectionLookup> compile)
        {
            var conditions = new List<Condition>();
            CollectConditions(set, conditions);
            var root = new Branch();
            var count = 0;
            var buffer = ArrayPool<int>.Shared.Rent(memberships.Length);
            try
            {
                var ids = buffer.AsSpan(0, memberships.Length);
                for (var i = 0; i < ids.Length; i++)
                {
                    ids[i] = i;
                }

                Partition(root, ids, 0);
            }
            finally
            {
                ArrayPool<int>.Shared.Return(buffer);
            }

            // Bound the size of the direct table by the number of distinct matches.
            if (memberships.Length <= count * 4)
            {
                _byId = new ResultSelectionLookup[memberships.Length];
                for (var id = 0; id < memberships.Length; id++)
                {
                    _byId[id] = Find(root, memberships[id]);
                }
            }
            else
            {
                _memberships = memberships;
                _root = root;
            }

            void Partition(Branch branch, Span<int> ids, int position)
            {
                while (position < conditions.Count && ids.Length > 1)
                {
                    var (index, skip) = conditions[position];
                    var word = index >> 6;
                    var mask = 1UL << index;
                    var matched = 0;
                    for (var i = 0; i < ids.Length; i++)
                    {
                        if ((memberships[ids[i]][word] & mask) != 0)
                        {
                            (ids[matched], ids[i]) = (ids[i], ids[matched]);
                            matched++;
                        }
                    }

                    if (matched == 0 || matched == ids.Length)
                    {
                        position = matched == 0 ? skip : position + 1;
                        continue;
                    }

                    branch.Word = word;
                    branch.Mask = mask;
                    branch.Matched = new Branch();
                    branch.Unmatched = new Branch();

                    // Only the smaller partition uses a stack frame.
                    if (matched <= ids.Length / 2)
                    {
                        Partition(branch.Matched, ids[..matched], position + 1);
                        branch = branch.Unmatched;
                        ids = ids[matched..];
                        position = skip;
                    }
                    else
                    {
                        Partition(branch.Unmatched, ids[matched..], skip);
                        branch = branch.Matched;
                        ids = ids[..matched];
                        position++;
                    }
                }

                branch.Lookup = compile(ids[0]);
                count++;
            }
        }

        public ResultSelectionLookup GetLookup(int id)
            => _byId is not null ? _byId[id] : Find(_root!, _memberships![id]);

        private static ResultSelectionLookup Find(Branch branch, ulong[] bits)
        {
            while (branch.Matched is not null)
            {
                branch = (bits[branch.Word] & branch.Mask) == 0
                    ? branch.Unmatched!
                    : branch.Matched;
            }

            return branch.Lookup!;
        }

        private static void CollectConditions(ResultSelectionSet set, List<Condition> conditions)
        {
            foreach (var fragment in set._fragments)
            {
                var body = fragment.Body;
                if (body._lookup == ResultSelectionLookup.Empty && body._typeLookups?.Abstract is null)
                {
                    continue;
                }

                if (fragment.TypeCondition is null)
                {
                    CollectConditions(body, conditions);
                }
                else if (GetIndex(fragment.TypeCondition) is var index and >= 0)
                {
                    var position = conditions.Count;
                    conditions.Add(default);
                    CollectConditions(body, conditions);
                    conditions[position] = new Condition(index, conditions.Count);
                }
            }
        }

        private readonly record struct Condition(int Index, int Skip);

        private sealed class Branch
        {
            public int Word { get; set; }
            public ulong Mask { get; set; }
            public Branch? Matched { get; set; }
            public Branch? Unmatched { get; set; }
            public ResultSelectionLookup? Lookup { get; set; }
        }
    }
}
