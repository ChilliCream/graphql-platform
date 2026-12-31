using Foam;
using static Foam.Flow;

namespace Transactions;

public static partial class Projects
{
    [Step]
    internal readonly partial record struct GetById(int Id)
    {
        private Result<Project> Execute([Scoped] Lease lease)
            => lease.Find(Id) is { } project ? Ok(project) : Error(new ProjectNotFound(Id));
    }
}
