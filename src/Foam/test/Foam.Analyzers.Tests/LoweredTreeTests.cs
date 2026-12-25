using Foam.Analyzers.Generators;

namespace Foam.Analyzers.Tests;

public sealed class LoweredTreeTests
{
    [Theory]
    [InlineData(
        "new Read(Id).Then(value => Flow.Ok(value + 1))",
        "Then(Value, __prepared => Then(CallAsync, value => Value))")]
    [InlineData(
        "new Read(Id).OrElse(failure => failure switch { Missing missing => Flow.Ok(missing.Id), _ => failure })",
        "Then(Value, __prepared => OrElse(CallAsync, failure => Then(Value, __prepared2 => "
            + "Switch(Value, [Then(Value, missing => Then(Value, __prepared3 => Value)), Fail]))))")]
    [InlineData(
        "Flow.Using(new Open(), lease => Flow.Ok(lease.Id), lease => Flow.Ok())",
        "Using(CallAsync, lease => Value, lease => Unit)")]
    public void Lower_Should_ReturnTheNodesOfTheComposition_When_ItIsLowered(string composition, string expected)
    {
        // act
        var plan = LoweredPlans.Lower($"private IStep<int> Execute() => {composition};");

        // assert
        Assert.Equal(expected, plan!.Root.Accept(new Outline()));
    }

    // Names each node with its operands, and each lambda with its parameter.
    private sealed class Outline : LoweredVisitor<string>
    {
        public override string VisitUnit(UnitNode node) => "Unit";

        public override string VisitValue(ValueNode node) => "Value";

        public override string VisitFail(FailNode node) => "Fail";

        public override string VisitSequence(SequenceNode node)
            => $"{node.Kind}({Of(node.First)}, {node.Slot.Name} => {Of(node.Second)})";

        public override string VisitConditional(ConditionalNode node)
            => $"Conditional({Of(node.Test)}, {Of(node.WhenTrue)}, {Of(node.WhenFalse)})";

        public override string VisitSwitch(SwitchNode node)
            => $"Switch({Of(node.Test)}, [{string.Join(", ", node.Arms.Select(Of))}])";

        public override string VisitOrElse(OrElseNode node)
            => $"OrElse({Of(node.Source)}, {node.Slot.Name} => {Of(node.Handler)})";

        public override string VisitForEach(ForEachNode node)
            => $"ForEach({Of(node.Source)}, {node.Item.Name} => {Of(node.Body)})";

        public override string VisitParallelForEach(ParallelForEachNode node)
            => $"ParallelForEach({Of(node.Source)}, {node.Item.Name} => {Of(node.Body)})";

        public override string VisitFinally(FinallyNode node) => $"Finally({Of(node.Body)}, {Of(node.Cleanup)})";

        public override string VisitUsing(UsingNode node)
        {
            var release = node.Release is { } step ? $", {step.Slot.Name} => {Of(step.Body)}" : "";
            return $"Using({Of(node.Acquire)}, {node.Resource.Name} => {Of(node.Body)}{release})";
        }

        public override string VisitProvide(ProvideNode node) => $"Provide({Of(node.Resource)}, {Of(node.Body)})";

        public override string VisitWhenAll(WhenAllNode node)
            => $"WhenAll({string.Join(", ", node.Branches.Select(branch => Of(branch.Body)))})";

        public override string VisitValidate(ValidateNode node)
            => $"Validate({string.Join(", ", node.Branches.Select(branch => Of(branch.Body)))})";

        public override string VisitInvoke(InvokeNode node) => $"Invoke({Of(node.Child)})";

        public override string VisitCall(CallNode node) => node.Target.FactoryMethod;

        public override string VisitCast(CastNode node) => $"Cast({Of(node.Source)})";

        public override string VisitConverted(ConvertedNode node) => $"Converted({Of(node.Source)})";

        private string Of(LoweredNode node) => node.Accept(this);
    }
}
