using Foam;

namespace Projects;

[Step]
public readonly partial record struct Remove([Pre<Writable>] Project Project)
{
    private Project Execute(ProjectStore store)
    {
        store.Remove(Project);
        return Project;
    }
}
