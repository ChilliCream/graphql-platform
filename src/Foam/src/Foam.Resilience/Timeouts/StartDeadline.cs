using static Foam.Flow;

namespace Foam.Resilience;

[Step]
internal readonly partial record struct StartDeadline(Deadline Deadline) : IUnobservedStep
{
    private Result<Deadline> Execute()
    {
        Deadline.Start();
        return Ok(Deadline);
    }
}
