using System.Collections.Immutable;
using static Foam.Flow;
namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record ReadProjects(IReadOnlyList<int> Ids)
{
    private IStep<ImmutableArray<Project>> Execute() => ForEach(Ids, id => new GetProjectById(id));
}
