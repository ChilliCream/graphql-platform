using System.Collections.Immutable;
using static Foam.Flow;
using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record ReadProjectsTogether(IReadOnlyList<int> Ids)
{
    private IStep<ImmutableArray<Project>> Execute() => ParallelForEach(Ids, id => GetProjectById(id));
}
