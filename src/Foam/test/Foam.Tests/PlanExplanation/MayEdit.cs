namespace Foam.Tests.PlanExplanation;

internal static partial class ProjectCalls
{
    [Step]
    internal readonly partial record struct MayEdit([Proves<Writable>(When = true)] Project Project)
    {
        private bool Execute() => Project.Writable;
    }
}
