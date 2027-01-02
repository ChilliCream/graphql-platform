using Foam.Analyzers.Models;

namespace Foam.Analyzers.Tests;

public sealed class TypedTreeTests
{
    [Fact]
    public void Read_Should_SetTheComputedTypeOnTheMapNode_When_TheMapResultIsInferred()
    {
        // act
        var plan = AnalyzedPlans.Semantics("new Read(Id).Map(x => x * 2).Then(value => new Read(value))").Plan;

        // assert
        var map = Assert.Single(plan.FlowChildren, static child => child.ComputedType is not null);
        Assert.Equal("global::System.Int32", map.ComputedType!.Value.Type);
        Assert.Equal(map.Address, map.ComputedType.Value.Address);
        Assert.Null(plan.ComputedType);
    }

    [Fact]
    public void Read_Should_SetTheCallTargetAndTheArgumentTypes_When_ACallHasAnArgument()
    {
        // act
        var plan = AnalyzedPlans.Semantics("new Read(Id).Then(value => new Read(value))").Plan;

        // assert
        var read = plan.FlowChildren[0];
        Assert.Equal("global::Read", read.CallTarget!.Value.StepType);
        var argument = Assert.Single(read.ExpressionOperands!.Arguments);
        Assert.Equal("global::System.Int32", argument.Typed!.Value.Type);
        Assert.Null(plan.CallTarget);
    }

    [Fact]
    public void Read_Should_SetTheCallTargetOfAWrapper_When_ACallWrapsAChild()
    {
        // act
        var plan = AnalyzedPlans.Semantics("new Observe<int>(new Read(Id)).Then(value => new Read(value))").Plan;

        // assert
        var wrapper = plan.FlowChildren[0];
        Assert.Equal("global::Observe<int>", wrapper.CallTarget!.Value.StepType);
        Assert.Equal("global::Read", wrapper.FlowChildren[0].CallTarget!.Value.StepType);
    }

    [Fact]
    public void Read_Should_SetTheSubjectTypeOnTheSwitch_When_ASwitchChoosesTheStep()
    {
        // act
        var plan = AnalyzedPlans
            .Semantics("new Read(Id).Then(value => (Id + 1) switch { 1 => new Read(1), _ => Flow.Ok(0) })")
            .Plan;

        // assert
        var choice = plan.FlowChildren[1];
        Assert.Equal(PlanOperationKind.Choice, choice.FlowKind);
        var match = Assert.IsType<ChoiceOperationInfo>(choice).SwitchOperands!;
        Assert.Equal("global::System.Int32", match.Subject.Type);
    }
}
