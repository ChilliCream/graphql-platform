using System.Collections.Immutable;
using static Foam.Flow;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record ComputeEach(int[] Values)
{
    private IStep<ImmutableArray<int>> Execute() => ForEach(Values, value => Ok(value + 1));
}
