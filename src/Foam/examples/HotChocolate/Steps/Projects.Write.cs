using Foam;

namespace ProjectTracker;

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Remove([Requires<Writable>] Project Project)
        {
            private Project Execute(ProjectStore store)
            {
                store.Remove(Project);
                return Project;
            }
        }

        [Step]
        public readonly partial record struct Rename([Requires<Writable>] Project Project, string Name)
        {
            private Project Execute(ProjectStore store)
            {
                var updated = Project with { Name = Name };
                store.Save(updated);
                return updated;
            }
        }
    }
}
