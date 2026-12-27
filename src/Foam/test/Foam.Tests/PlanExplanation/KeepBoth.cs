using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record KeepBoth(Files.Kind Input)
{
    private IStep<Files.Kind> Execute() => Keep(new Folders.Kind(Input.Value)).Then(kind => Keep(Input));
}
