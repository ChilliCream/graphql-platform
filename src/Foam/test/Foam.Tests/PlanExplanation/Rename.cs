namespace Foam.Tests.PlanExplanation;

[Step]
internal readonly partial record struct Rename([Requires<Writable>] Project Project, string Name)
{
    private Project Execute(ProjectStore store) => store.Save(Project with { Name = Name });
}
