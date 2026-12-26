using Foam;

namespace Projects;

[Step]
public readonly partial record struct Remove([Requires<Writable>] Project Project)
{
    private Project Execute(ProjectStore store)
    {
        store.Remove(Project);
        return Project;
    }
}
