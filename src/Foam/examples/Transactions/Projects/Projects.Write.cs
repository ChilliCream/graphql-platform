using Foam;
using static Foam.Flow;

namespace Transactions;

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        internal readonly partial record struct Create(int Id, string Name)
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
    }
}
