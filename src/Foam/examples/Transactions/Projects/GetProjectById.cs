using Foam;
using static Foam.Flow;

namespace Transactions;

[Step]
internal readonly partial record struct GetProjectById(int Id)
{
    private Result<Project> Execute([Scoped] Lease lease)
        => lease.Find(Id) is { } project ? Ok(project) : Error(new ProjectNotFound(Id));
}
