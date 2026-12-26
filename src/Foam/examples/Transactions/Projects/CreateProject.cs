using Foam;
using static Foam.Flow;

namespace Transactions;

[Step]
internal readonly partial record struct CreateProject(int Id, string Name)
{
    private Result<Project> Execute([Scoped] Lease lease)
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            return Error(new InvalidName());
        }
        var project = new Project(Id, Name);
        lease.Stage(project);
        return Ok(project);
    }
}
