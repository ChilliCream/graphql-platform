using System.Collections.Immutable;
using static Foam.Flow;
using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record ReadProjects(IReadOnlyList<int> Ids)
{
    private IStep<ImmutableArray<Project>> Execute() => ForEach(Ids, id => GetProjectById(id));
}
