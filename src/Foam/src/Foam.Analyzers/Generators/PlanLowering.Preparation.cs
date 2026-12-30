using Foam.Analyzers.Models;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Generators;

internal sealed partial class PlanLowering
{
    private delegate LoweredNode? PreparedOperand(IReadOnlyList<Slot> scope);

    private readonly record struct PrepareContinuation(string Type, ApplyPreparation Apply)
    {
        public static PrepareContinuation Identity(string type) => new(type, static (operand, scope) => operand(scope));
    }

    private delegate LoweredNode? ApplyPreparation(PreparedOperand operand, IReadOnlyList<Slot> scope);

    // Preparing an eager argument is itself a typed computation. The step is captured once;
    // running the operand reads the capture without rebuilding it or running it early.
    private LoweredNode? Prepare(
        PlanOperationInfo node,
        string type,
        IReadOnlyList<Slot> scope,
        PrepareContinuation next)
        => node.Accept(Preparer, new(type, scope, next));

    private LoweredNode? PrepareDefault(PlanOperationInfo node, PrepareSite site)
        => site.Next.Apply(final => Lower(node, site.Type, final), site.Scope);

    // A call and a variable are captured as a step; a wrapper prepares the arguments around its child.
    private LoweredNode? PrepareCall(PlanOperationInfo node, PrepareSite site)
    {
        var (type, scope, next) = site;
        var operands = node.ExpressionOperands;
        if (node.FlowKind is Call or Variable && operands is not null && !node.IsMethodGroup)
        {
            var target = GetTarget(node, operands.Expression.Span, type);
            var create = Function(
                new("Call", node.Call?.Step.Name ?? node.FlowName ?? type, target.ReturnType),
                scope,
                operands.Expression,
                CallBoundary(node, target));
            return Capture(
                scope,
                CaptureAt(target, node.MappedLocation),
                create,
                (parameter, inner, _) =>
                    next.Apply(_ => EmitCall(node, type, target, Compute(Read(parameter), parameter)), inner));
        }
        if (node.FlowKind == Wrapper && operands is not null)
        {
            return PrepareWrapper(node, type, scope, operands, next);
        }
        return PrepareDefault(node, site);
    }

    private LoweredNode? PrepareOk(PlanOperationInfo node, PrepareSite site)
    {
        var (type, scope, next) = site;
        if (node.FlowKind == Ok
            && node.ExpressionOperands is { IsInvocation: true, Arguments: { Count: 1 } arguments })
        {
            var value = arguments[0];
            var compute = Function(new("Ok", type, type), scope, value, OkBoundary(type, value));
            return Capture(
                scope,
                new(type, node.MappedLocation),
                compute,
                (parameter, inner, _) =>
                    next.Apply(_ => AddScalar(type, Compute(Read(parameter), parameter), node.MappedLocation), inner));
        }
        return PrepareDefault(node, site);
    }

    private LoweredNode? PrepareFail(PlanOperationInfo node, PrepareSite site)
    {
        var (type, scope, next) = site;
        if (node.FlowKind == Fail && node.ExpressionOperands is { IsInvocation: true } operands)
        {
            var compute = FailureFunction(node, "Fail", node.OperationType ?? type, scope, operands.Expression);
            return Capture(
                scope,
                new(FailureType, node.MappedLocation),
                compute,
                (parameter, inner, _) =>
                    next.Apply(_ => AddFailure(type, Compute(Read(parameter), parameter), node.MappedLocation), inner));
        }
        return PrepareDefault(node, site);
    }

    private LoweredNode? PrepareChoice(ChoiceOperationInfo node, PrepareSite site)
    {
        var (type, scope, next) = site;
        if (node.FlowKind == Choice
            && node.ConditionalOperands is { } conditional
            && node.FlowChildren.Count == 2)
        {
            AddBranches(conditional, scope);
            if (node.FlowChildren.Any(static branch => branch.Form == PlanForm.Pattern))
            {
                return WritePatternConditional(node, type, scope, conditional, next);
            }
            var test = Condition(type, scope, conditional, node.MappedLocation);
            var yes = Prepare(node.FlowChildren[0], type, scope, next);
            var no = Prepare(node.FlowChildren[1], type, scope, next);
            return yes is null || no is null ? null : AddConditional(next.Type, test, (yes, no), node.MappedLocation);
        }
        return node.SwitchOperands is { } match
            ? WriteSwitch(node, type, scope, match, next)
            : PrepareDefault(node, site);
    }

    private LoweredNode? PrepareProvide(ProvideOperationInfo node, PrepareSite site)
        => node is { FlowKind: Provide, CopiedOperand: { } resource }
            ? WriteProvide(node, site.Type, site.Scope, resource, site.Next)
            : PrepareDefault(node, site);

    private LoweredNode? PrepareWhen(WhenOperationInfo node, PrepareSite site)
        => node is { FlowKind: When, CopiedOperand: { } predicate }
            ? WriteWhen(node, site.Type, site.Scope, predicate, site.Next)
            : PrepareDefault(node, site);

    private LoweredNode? PrepareIfNull(IfNullOperationInfo node, PrepareSite site)
    {
        var (type, scope, next) = site;
        if (ValueType(node.FlowChildren[0]) is not { } input)
        {
            return null;
        }
        return Prepare(
            node.FlowChildren[0],
            input,
            scope,
            new(
                next.Type,
                (source, inner) => next.Apply(final => WriteIfNull(node, (input, type), final, source), inner)));
    }

    private LoweredNode? WriteIfNull(
        IfNullOperationInfo node,
        (string Input, string Output) types,
        IReadOnlyList<Slot> scope,
        PreparedOperand source)
    {
        if (source(scope) is not { } first)
        {
            return null;
        }
        var slot = Parameter(UniqueName("__value"), types.Input, node.MappedLocation);
        var test = AddComputed("bool", Compute($"{Read(slot)} is null", slot));
        if (Lower(node.FlowChildren[1], types.Output, [.. scope, slot]) is not { } missing)
        {
            return null;
        }
        // The pattern converts a Nullable<T> and a nullable reference alike.
        var present = UniqueName("__present");
        var value = AddComputed(
            types.Output,
            Compute($"{Read(slot)} is {{ }} {present} ? {present} : default({types.Output})!", slot));
        var checkedValue = AddConditional(types.Output, test, (missing, value), node.MappedLocation);
        return AddSequence("Then", first, slot, checkedValue, (node.MappedLocation, node.MappedLocation));
    }

    private LoweredNode? PrepareRecovery(PlanOperationInfo node, PrepareSite site)
    {
        var (type, scope, next) = site;
        if (node is { FlowKind: Fallback, Form: PlanForm.OrElse or PlanForm.WholeMapError })
        {
            return Prepare(
                node.FlowChildren[0],
                type,
                scope,
                new(
                    next.Type,
                    (first, inner) => next.Apply(final => WriteWholeRecovery(node, type, final, first), inner)));
        }
        return PrepareChain(node, site);
    }

    // The two sides of a bind, a recovery or a finally are prepared before the node that joins them.
    private LoweredNode? PrepareChain(PlanOperationInfo node, PrepareSite site)
    {
        var (type, scope, next) = site;
        if (node.FlowKind is Bind or Do or Fallback or Finally)
        {
            var eager = node.FlowKind is Fallback or Finally || node.Form is null;
            var firstType = node.FlowKind is Bind or Do ? ValueType(node.FlowChildren[0]) : type;
            var secondType = node.FlowKind switch
            {
                Finally => Unit,
                Do => ActionValueType(node),
                _ => type
            };
            if (firstType is null || eager && secondType is null)
            {
                return null;
            }
            return Prepare(
                node.FlowChildren[0],
                firstType,
                scope,
                new(
                    next.Type,
                    (first, inner) =>
                        eager
                            ? Prepare(
                                node.FlowChildren[1],
                                secondType!,
                                inner,
                                new(
                                    next.Type,
                                    (second, both) =>
                                        next.Apply(final => JoinEager(node, firstType, final, first, second), both)))
                            : next.Apply(final => Continue(node, type, final, first), inner)));
        }
        return PrepareDefault(node, site);
    }

    private LoweredNode? JoinEager(
        PlanOperationInfo node,
        string firstType,
        IReadOnlyList<Slot> scope,
        PreparedOperand first,
        PreparedOperand second)
    {
        if (first(scope) is not { } source)
        {
            return null;
        }
        if (node.FlowKind == Finally)
        {
            var cleanup = second(scope);
            return cleanup is null ? null : AddFinally(firstType, source, cleanup, node.MappedLocation);
        }
        var argument = Parameter(
            UniqueName("__ignored"),
            node.FlowKind == Fallback ? FailureType : firstType,
            node.MappedLocation);
        if (second([.. scope, argument]) is not { } continuation)
        {
            return null;
        }
        return node.FlowKind == Fallback
            ? AddFallback(
                firstType,
                source,
                new(argument, continuation, node.MappedLocation),
                node.MappedLocation,
                readmit: node.Form == PlanForm.OrElseStep)
            : AddSequence(
                node.FlowKind == Do ? "Do" : "Then",
                source,
                argument,
                continuation,
                (node.MappedLocation, node.MappedLocation));
    }

    private LoweredNode? Capture(
        IReadOnlyList<Slot> scope,
        CaptureSite site,
        ScopedCompute compute,
        Func<Slot, IReadOnlyList<Slot>, LoweredNode, LoweredNode?> next,
        (string Name, int Declaration)? variable = null)
    {
        var (type, location) = site;
        var value = AddScalar(type, compute, location);
        var slot = Parameter(variable?.Name ?? UniqueName("__prepared"), type, location) with
        {
            Declaration = variable?.Declaration ?? -1,
            FactoryReturnType = site.FactoryReturnType,
            IsDynamic = site.IsDynamic
        };
        var body = next(slot, [.. scope, slot], value);
        return body is null ? null : AddSequence("Then", value, slot, body, (location, location));
    }

    private readonly record struct CaptureSite(string Type, LocationInfo? Location)
    {
        public string? FactoryReturnType { get; init; }

        public bool IsDynamic { get; init; }
    }

    private static CaptureSite CaptureAt(CallTarget target, LocationInfo? location)
        => new(target.StepType, location) { FactoryReturnType = target.ExpectedFactory };
}
