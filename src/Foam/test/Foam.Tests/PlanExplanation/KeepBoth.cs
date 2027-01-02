namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record KeepBoth(Files.Kind Input)
{
    private IStep<Files.Kind> Execute()
        => ValueSteps.Keep(new Folders.Kind(Input.Value)).Then(kind => ValueSteps.Keep(Input));
}
