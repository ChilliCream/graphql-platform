using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

internal sealed partial class PlanLowering
{
    private LoweredNode? WriteProvide(
        PlanOperationInfo node,
        string type,
        IReadOnlyList<Slot> scope,
        OperandInfo resource,
        PrepareContinuation next)
    {
        var resourceType = node.OperationType ?? FindSlot(resource.Span, scope)?.Type ?? resource.Typed?.Type;
        if (resourceType is null)
        {
            return null;
        }
        var name = new HelperName("Resource", resourceType, resourceType);
        // The authored argument conversion owns its warning, not the generated resource return.
        var boundary = OkBoundary(resourceType, resource);
        var compute = Function(name, scope, resource, boundary);
        return node.Form == PlanForm.ResourceFirst
            ? Capture(
                scope,
                new(resourceType, node.MappedLocation),
                compute,
                (captured, inner, _) =>
                    Prepare(
                        node.FlowChildren[0],
                        type,
                        inner,
                        new(next.Type, (child, both) => next.Apply(final => Make(final, captured, child), both))))
            : Prepare(
                node.FlowChildren[0],
                type,
                scope,
                new(
                    next.Type,
                    (child, inner) =>
                        Capture(
                            inner,
                            new(resourceType, node.MappedLocation),
                            Function(name, inner, resource, boundary),
                            (captured, both, _) => next.Apply(final => Make(final, captured, child), both))));

        LoweredNode? Make(IReadOnlyList<Slot> visible, Slot captured, PreparedOperand child)
        {
            if (child(visible) is not { } body)
            {
                return null;
            }
            var value = AddComputed(resourceType, Compute(Read(captured), captured));
            if (node.FlowChildren.Count == 1)
            {
                // The tree already diagnoses a resource that violates Provide's notnull constraint.
                return Add(
                    new ProvideNode(type, resourceType, value, body, node.MappedLocation)
                    {
                        HasCompiledForm = !resourceType.EndsWith("?", StringComparison.Ordinal)
                    });
            }
            if (node.FlowChildren[1].ExpressionOperands is not { IsInvocation: true } failure)
            {
                return null;
            }
            var translation = FailureFunction(node.FlowChildren[1], "Cancellation", type, visible, failure.Expression);
            return Add(
                new ProvideNode(type, resourceType, value, body, node.MappedLocation)
                {
                    Cancellation = translation,
                    CancellationLocation = node.FlowChildren[1].MappedLocation
                });
        }
    }

    private LoweredNode? WriteWhen(
        PlanOperationInfo node,
        string type,
        IReadOnlyList<Slot> scope,
        OperandInfo condition,
        PrepareContinuation next)
    {
        if (type != Unit)
        {
            return null;
        }
        // As with Provide, the scalar argument can be written before or after the step.
        return node.Form == PlanForm.ResourceFirst
            ? CaptureCondition(
                scope,
                (test, inner, _) =>
                    Prepare(
                        node.FlowChildren[0],
                        Unit,
                        inner,
                        new(next.Type, (child, both) => next.Apply(final => Make(final, child, test), both))))
            : Prepare(
                node.FlowChildren[0],
                Unit,
                scope,
                new(
                    next.Type,
                    (child, inner) =>
                        CaptureCondition(
                            inner,
                            (test, both, _) => next.Apply(final => Make(final, child, test), both))));

        LoweredNode? CaptureCondition(
            IReadOnlyList<Slot> visible,
            Func<Slot, IReadOnlyList<Slot>, LoweredNode, LoweredNode?> continuation)
            => Capture(
                visible,
                new("bool", node.MappedLocation),
                Function(new("When", Unit, "bool"), visible, condition),
                continuation);

        LoweredNode? Make(IReadOnlyList<Slot> visible, PreparedOperand child, Slot test)
        {
            if (child(visible) is not { } body)
            {
                return null;
            }
            var value = AddComputed("bool", Compute(Read(test), test));
            var skip = Add(new UnitNode(IsLocated: false, null));
            return AddConditional(type, value, (body, skip), node.MappedLocation);
        }
    }
}
