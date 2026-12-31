namespace Foam.Tests.PlanExplanation;

internal static partial class ProjectCalls
{
    [Step]
    internal readonly partial record struct ReleaseProject(int Id)
    {
        private void Execute() { }
    }
}
