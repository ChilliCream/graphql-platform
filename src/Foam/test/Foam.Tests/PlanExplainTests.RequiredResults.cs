namespace Foam.Tests.PlanExplanation;

public sealed partial class PlanExplainTests
{
    [Fact]
    public void Explain_Should_ShowTheRequiredResultCheck_When_APlanCallsALookupWithARequirement()
    {
        // arrange
        var plan = ReadWritableProject.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            ReadWritableProject(int Id)
              returns: Project
              can fail with: AccessDenied

              project = ProjectCalls.LoadForWrite
                needs a check of Writable on the result
              ProjectCalls.CanWrite (uses project)
                establishes: Writable on Project
                can fail with: AccessDenied
                steps:
                  if
                    continue
                  else
                    fail
              return a computed Project (uses project)
            """,
            text);
    }
}
