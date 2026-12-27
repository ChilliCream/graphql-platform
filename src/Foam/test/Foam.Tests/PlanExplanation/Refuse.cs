using static Foam.Flow;

namespace Foam.Tests.PlanExplanation;

[Step]
internal readonly partial record struct Refuse(int Id)
{
    private Result<int> Execute() => Id < 0 ? Error(new Denied(Id)) : Ok(Id);
}
