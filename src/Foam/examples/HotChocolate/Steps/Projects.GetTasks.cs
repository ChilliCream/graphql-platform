using Foam;

namespace ProjectTracker;

public static partial class Projects
{
    [Step]
    public readonly partial record struct GetTasks(int ProjectId)
    {
        private ProjectTask[] Execute(ProjectStore store) => store.GetTasks(ProjectId);
    }
}
