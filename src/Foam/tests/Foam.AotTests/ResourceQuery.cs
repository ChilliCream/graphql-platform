using static Foam.Flow;

namespace Foam.AotTests;

[Step]
internal readonly partial record struct ResourceQuery(Lease Lease)
{
    private IStep<int> Execute()
        => Using(Ok(Lease), lease =>
            from first in Steps.Constant(lease.Value)
            from second in Steps.Constant(first + 1)
            from combined in Steps.Constant(first * 10 + second)
            select combined);
}
