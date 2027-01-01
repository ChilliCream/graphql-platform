namespace Foam.Tests.PlanExplanation;

internal static partial class ProjectCalls
{
    [Step]
    internal sealed partial record LoadForWrite(int Id)
    {
        [return: Requires<Writable>]
        private Project Execute() => new(Id, "Draft", true);
    }
}
