using Foam;
using static Foam.Flow;

namespace Projects;

[Step]
internal readonly partial record struct Rename(Project Project, string Name)
{
    private Result<Project> Execute(ProjectStore store)
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            return Error(new InvalidName());
        }

        store.Current = Project with { Name = Name };
        return Ok(store.Current);
    }
}
