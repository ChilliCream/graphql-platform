namespace Foam.Tests.PlanExplanation;

[StepContract(HasOpenErrors = true)]
internal sealed record OpenPlan(IStep<int> Child) : IStep<int>
{
    IPlan<int> IStep<int>.Plan => throw new NotSupportedException();
}
