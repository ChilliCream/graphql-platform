using System.Globalization;
using Foam.Analyzers.FileBuilders;
using Foam.Analyzers.Models;
using static Foam.Analyzers.Generators.PlanLowering;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Prints each node of a lowered plan as the statement that builds it.
/// </summary>
internal sealed class NodeFactoryPrinter(string owner) : LoweredVisitor<string>
{
    public string Print(LoweredNode node) => node.Accept(this);

    public override string VisitUnit(UnitNode node)
    {
        var location = node.IsLocated ? $", {Location(node.Location)}" : "";
        return Declare(node, $"{Factory}.Ok<{Types(Unit)}>(default({Unit}){location})");
    }

    public override string VisitValue(ValueNode node)
    {
        var location = node.IsLocated ? Location(node.Location) : null;
        return Declare(node, $"{Factory}.Ok<{Types(node.Type)}>({node.Compute.Arguments(location)})");
    }

    public override string VisitFail(FailNode node)
        => Declare(node, $"{Factory}.Fail<{Types(node.Type)}>({node.Compute.Arguments(Location(node.Location))})");

    public override string VisitSequence(SequenceNode node)
        => Declare(
            node,
            $"{Factory}.{node.Kind}({node.First.Name}, {Lambda(node.Slot, node.Second, node.LambdaLocation)}, "
                + $"{Location(node.Location)})");

    public override string VisitConditional(ConditionalNode node)
        => Declare(
            node,
            $"{Factory}.Conditional({node.Test.Name}, {node.WhenTrue.Name}, {node.WhenFalse.Name}, "
                + $"{Location(node.Location)})");

    public override string VisitSwitch(SwitchNode node)
    {
        var cases = node.Arms.Select(
            (arm, index) =>
                FormattableString.Invariant($"{Factory}.Case<{Types("int")}, {node.Type}>({index}, {arm.Name})"));
        return Declare(
            node,
            $"{Factory}.Switch({node.Test.Name}, [{string.Join(", ", cases)}], "
                + $"{Factory}.Ok<{Types(node.Type)}>({node.Unreachable}), static (left, right) => left == right, "
                + $"{Location(node.Location)})");
    }

    public override string VisitOrElse(OrElseNode node)
        => Declare(
            node,
            $"{Factory}.OrElse({node.Source.Name}, {Lambda(node.Slot, node.Handler, node.HandlerLocation)}, "
                + $"{Location(node.Location)})");

    public override string VisitForEach(ForEachNode node)
        => Declare(
            node,
            $"{Factory}.ForEach({node.Source.Name}, {Lambda(node.Item, node.Body, node.BodyLocation)}, "
                + $"{Location(node.Location)})");

    public override string VisitParallelForEach(ParallelForEachNode node)
        => Declare(
            node,
            $"{Factory}.ParallelForEach({node.Source.Name}, {Lambda(node.Item, node.Body, node.BodyLocation)}, "
                + $"{node.Limit?.Name ?? "null"}, {(node.CollectResults ? "true" : "false")}, "
                + $"{Location(node.Location)})");

    public override string VisitFinally(FinallyNode node)
        => Declare(node, $"{Factory}.Finally({node.Body.Name}, {node.Cleanup.Name}, {Location(node.Location)})");

    public override string VisitUsing(UsingNode node)
    {
        var release = node.Release is { } step ? $"{Lambda(step.Slot, step.Body, step.Location)}, " : "";
        return Declare(
            node,
            $"{Factory}.Using({node.Acquire.Name}, {Lambda(node.Resource, node.Body, node.BodyLocation)}, "
                + $"{release}{Location(node.Location)})");
    }

    public override string VisitProvide(ProvideNode node)
    {
        var location = Location(node.Location);
        var translation = node.Cancellation is { } canceled ? canceled.Arguments(location) : location;
        return Declare(node, $"{Factory}.Provide({node.Resource.Name}, {node.Body.Name}, {translation})");
    }

    public override string VisitWhenAll(WhenAllNode node)
        => Declare(
            node,
            $"{Factory}.WhenAll({string.Join(", ", node.Branches.Select(static branch => branch.Body.Name))}, "
                + $"{Location(node.Location)})");

    public override string VisitValidate(ValidateNode node)
    {
        var branches = node.Branches.Select(
            (branch, index) =>
                $"{Factory}.ValidateBranch({branch.Body.Name}, "
                + $"{Hidden} static (ref {node.Type} values, {branch.Type} value) => "
                + $"values.Item{(index + 1).ToString(CultureInfo.InvariantCulture)} = value)");
        return Declare(node, $"{Factory}.Validate([{string.Join(", ", branches)}], {Location(node.Location)})");
    }

    public override string VisitInvoke(InvokeNode node)
        => Declare(node, $"{Factory}.Invoke({node.Child.Name}, {Location(node.Location)})");

    public override string VisitCall(CallNode node)
    {
        var target = node.Target;
        var contract =
            node.Call.Call is { } call
                ? CallContractWriter.FormatCall(
                    call.Dependencies,
                    target.ServiceOwner,
                    target.ContractStepType,
                    hasLinkedPlan: target.Plan.Length != 0,
                    leafPlan: target.LeafPlan)
            : node.Call.FlowKind == Variable && node.Call.ChildInputIndex >= 0
                ? CallContractWriter.FormatChildDispatch(node.Call.ChildInputIndex) : "null";
        var factoryMethod = target.ChildArgument is null ? target.FactoryMethod : "CallWithChildArgument";
        var childArgument = target.ChildArgument is { } child
            ? $", {child.Index.ToString(CultureInfo.InvariantCulture)}, {child.Parameter}, {child.Construction.Name}"
            : "";
        var errors = string.Join(", ", node.Call.DeclaredErrors.Select(static error => $"typeof({error})"));
        var parameters = string.Join(
            ", ",
            node.Factory.Reads.Select(static slot => slot.Field).Distinct(StringComparer.Ordinal));
        var number = node.Number == 0 ? "" : FormattableString.Invariant($", call: {node.Number}");
        var synchronous = target.IsSynchronous ? ", isSynchronous: true" : "";
        return Declare(
            node,
            $"{Factory}.{factoryMethod}<{Types(target.StepType)}, {node.Type}>"
                + $"({node.Factory.Function}{target.Plan}{childArgument}, "
                + $"parametersRead: [{parameters}], contract: {contract}, declaredErrors: [{errors}], "
                + $"location: {Location(node.Call.MappedLocation)}{number}{synchronous})");
    }

    public override string VisitCast(CastNode node)
        => Declare(node, $"(global::Foam.PlanNode<{Types(node.Type)}>){node.Source.Name}!");

    // The declared type, unlike `var`, converts the source without inserting another node.
    public override string VisitConverted(ConvertedNode node)
        => $"global::Foam.PlanNode<{Types(node.Type)}> {node.Name} = {node.Source.Name};";

    private static string Declare(LoweredNode node, string factory) => $"var {node.Name} = {factory};";

    private static string Lambda(Slot parameter, LoweredNode body, LocationInfo? location)
        => $"{Factory}.Lambda({parameter.Field}, {body.Name}, {Location(location)})";

    private string Types(string value) => $"{owner}, {value}";
}
