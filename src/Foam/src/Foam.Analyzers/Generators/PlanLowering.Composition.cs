using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Generators;

internal sealed partial class PlanLowering
{
    private LoweredNode? Continue(
        PlanOperationInfo node,
        string type,
        IReadOnlyList<Slot> scope,
        PreparedOperand? prepared = null)
    {
        if (ValueType(node.FlowChildren[0]) is not { } input)
        {
            return null;
        }
        var next = node.FlowChildren[1];
        var output =
            node.FlowKind == Do
                ? ValueType(next) ?? (next is { FlowKind: Bind, Form: PlanForm.Map } ? "global::System.Object?" : null)
                : type;
        if (output is null
            || (prepared is null ? Lower(node.FlowChildren[0], input, scope) : prepared(scope)) is not { } first)
        {
            return null;
        }
        var name =
            node.Form == PlanForm.MethodGroup || node.LocalNames.Count != 1
                ? UniqueName("__argument")
                : CSharpIdentifier.Escape(node.LocalNames[0]);
        var slot = Parameter(name, input, node.MappedLocation) with
        {
            Declaration =
                node.Form != PlanForm.MethodGroup && node.LocalNames.Count == 1 ? node.LocalDeclarations[0] : -1
        };
        Slot[] parameters;
        if (node.LocalNames.Count > 1)
        {
            if (TupleItems.Types(input, node.LocalNames.Count) is not { } items)
            {
                return null;
            }

            parameters = [.. scope, .. TupleSlots(slot, (node.LocalNames, node.LocalDeclarations), items)];
        }
        else
        {
            parameters = [.. scope, slot];
        }
        var second =
            node.Form == PlanForm.Map
                ? node is ContinuationOperationInfo { AuthoredOperands.Body: { } projection }
                    ? MapProjection(node, type, parameters, projection, next.MappedLocation)
                    : null
                : Lower(next, output, parameters);
        if (second is null)
        {
            return null;
        }
        var factory =
            node.Form == PlanForm.Map ? "Map"
            : node.FlowKind == Do ? "Do" : "Then";
        return AddSequence(factory, first, slot, second, (node.MappedLocation, next.MappedLocation));
    }

    private LoweredNode? MapProjection(
        PlanOperationInfo node,
        string type,
        IReadOnlyList<Slot> scope,
        OperandInfo projection,
        LocationInfo? location)
    {
        if (node is ContinuationOperationInfo { AuthoredOperands.ProjectionDelegate: { } selector })
        {
            var input = scope[scope.Count - 1];
            var arguments =
                selector.ParameterCount == 1
                    ? input.Name
                    : string.Join(
                        ", ",
                        Enumerable.Range(1, selector.ParameterCount).Select(i => $"{input.Name}.Item{i}"));
            var call = Helper(
                new("Map", type, type),
                projection,
                [input],
                new($"(({selector.Type})", $")({arguments})"));
            return AddScalar(type, call, location);
        }

        var forgivesNull =
            node.ComputedType is { } computed
            && (
                computed.ForgivesNull
                || computed.Type is { } inferred
                    && inferred.Length == type.Length + 1
                    && inferred[type.Length] == '?'
                    && inferred.StartsWith(type, StringComparison.Ordinal));
        var boundary = forgivesNull ? ResultBoundary(type, projection.Flags) : default;
        if ((projection.Flags & OperandFlags.Tuple) != 0
            && type == record.Contract.Value
            && type.StartsWith("(", StringComparison.Ordinal)
            && source.WarningsEnabled)
        {
            boundary = new("((", "))!");
        }
        return Projection(
            new("Map", type, type),
            scope,
            projection,
            location,
            boundary,
            nullableBlockReturn: forgivesNull
                && (projection.Flags & OperandFlags.Block) != 0
                && type == record.Contract.Value
                && !type.EndsWith("?", StringComparison.Ordinal));
    }

    private LoweredNode? Branch(
        PlanOperationInfo node,
        string type,
        IReadOnlyList<Slot> scope,
        ConditionalOperandsInfo conditional)
    {
        if (node.FlowChildren.Count != 2)
        {
            return null;
        }
        AddBranches(conditional, scope);
        if (node.FlowChildren.Any(static branch => branch.Form == PlanForm.Pattern))
        {
            return WritePatternConditional(node, type, scope, conditional, PrepareContinuation.Identity(type));
        }
        var condition = Condition(type, scope, conditional, node.MappedLocation);
        var yes = Lower(node.FlowChildren[0], type, scope);
        var no = Lower(node.FlowChildren[1], type, scope);
        return yes is null || no is null ? null : AddConditional(type, condition, (yes, no), node.MappedLocation);
    }

    private LoweredNode Condition(
        string type,
        IReadOnlyList<Slot> scope,
        ConditionalOperandsInfo conditional,
        LocationInfo? location)
        => Scalar(
            new("Condition", type, "bool"),
            scope,
            conditional.Condition,
            location,
            // C# tests such a condition with its operator true, which a conversion to bool does not use.
            conditional.IsDynamic || conditional.UsesTrueOperator
                ? new("(", ") ? true : false")
                : default);

    private LoweredNode? WriteUsing(PlanOperationInfo node, string type, IReadOnlyList<Slot> scope)
    {
        if (node.LocalNames.Count is not (1 or 2)
            || ValueType(node.FlowChildren[0]) is not { } input
            || Lower(node.FlowChildren[0], input, scope) is not { } acquire)
        {
            return null;
        }
        var bodySlot = Parameter(CSharpIdentifier.Escape(node.LocalNames[0]), input, node.MappedLocation) with
        {
            Declaration = node.LocalDeclarations[0]
        };
        var body = Lower(node.FlowChildren[1], type, [.. scope, bodySlot]);
        if (body is null)
        {
            return null;
        }
        var scoped = new UsingNode(
            type,
            acquire,
            bodySlot,
            body,
            node.FlowChildren[1].MappedLocation,
            node.MappedLocation);
        if (node.FlowChildren.Count == 2)
        {
            return Add(scoped);
        }
        var releaseSlot = Parameter(CSharpIdentifier.Escape(node.LocalNames[1]), input, node.MappedLocation) with
        {
            Declaration = node.LocalDeclarations[1]
        };
        var release = Lower(node.FlowChildren[2], Unit, [.. scope, releaseSlot]);
        return release is null
            ? null
            : Add(scoped with { Release = (releaseSlot, release, node.FlowChildren[2].MappedLocation) });
    }

    private LoweredNode? Query(PlanOperationInfo node, string type, IReadOnlyList<Slot> scope)
    {
        // Only a query that ends in a select, without a continuation, has this form.
        var end = node.FlowChildren.Count - 1;
        var select = node.FlowChildren[end];
        if (node.FlowChildren[0] is not { FlowKind: From, RangeVariable: { } variable, FlowChildren.Count: 1 } first
            || first.Form == PlanForm.Typed
            || (select.FlowKind != From && select.CopiedOperand is null)
            || ValueType(first.FlowChildren[0]) is not { } input
            || Lower(first.FlowChildren[0], input, scope) is not { } source)
        {
            return null;
        }
        var firstSlot = Parameter(variable, input, first.MappedLocation) with
        {
            Declaration = first.LocalDeclarations[0]
        };
        return Tail(1, source, firstSlot, scope);

        ExpressionAffixes QueryResult(
            PlanOperationInfo projection,
            string resultType,
            OperandInfo value,
            bool terminal = false)
            // The parentheses disambiguate a bare slot name from a cast followed by unary '!'.
            => projection.ComputedType is { ForgivesNull: true }
            && (value.Flags & OperandFlags.SuppressedNull) == 0
            && !resultType.EndsWith("?", StringComparison.Ordinal)
                ? new("((", "))!")
            : terminal ? ResultBoundary(resultType, value.Flags) : default;

        LoweredNode? Tail(int index, LoweredNode current, Slot parameter, IReadOnlyList<Slot> outer)
        {
            var clause = node.FlowChildren[index];
            Slot[] visible = [.. outer, parameter];
            if (index == end && clause.FlowKind == From)
            {
                // A select that holds a step runs it as the last step of the query.
                var selected = Lower(clause.FlowChildren[0], type, visible);
                return selected is null
                    ? null
                    : AddSequence("Then", current, parameter, selected, (clause.MappedLocation, clause.MappedLocation));
            }
            if (index == end)
            {
                var projection = Projection(
                    new("Select", type, type),
                    visible,
                    select.CopiedOperand!,
                    clause.MappedLocation,
                    QueryResult(node, type, select.CopiedOperand!, terminal: true));
                return projection is null
                    ? null
                    : AddSequence("Map", current, parameter, projection, (node.MappedLocation, clause.MappedLocation));
            }
            switch (clause.FlowKind)
            {
                case From
                    when clause is { RangeVariable: { } range, FlowChildren.Count: 1 } && clause.Form != PlanForm.Typed:
                    if (ValueType(clause.FlowChildren[0]) is not { } valueType)
                    {
                        return null;
                    }
                    var step = Lower(clause.FlowChildren[0], valueType, visible);
                    if (step is null)
                    {
                        return null;
                    }
                    var next = Parameter(range, valueType, clause.MappedLocation) with
                    {
                        Declaration = clause.LocalDeclarations[0]
                    };
                    var chain = Tail(index + 1, step, next, visible);
                    return chain is null
                        ? null
                        : AddSequence(
                            "Then",
                            current,
                            parameter,
                            chain,
                            (clause.MappedLocation, clause.MappedLocation));
                case Let
                    when clause.CopiedOperand is { } returned
                        && index == end - 1
                        && select.Form == PlanForm.SelectsLastLet:
                    var projectionBody = Projection(
                        new("Let", clause.LocalNames[0], type),
                        visible,
                        returned,
                        clause.MappedLocation,
                        QueryResult(clause, type, returned, terminal: true));
                    return projectionBody is null
                        ? null
                        : AddSequence(
                            "Map",
                            current,
                            parameter,
                            projectionBody,
                            (node.MappedLocation, clause.MappedLocation));
                case Let
                    when clause is { RangeVariable: { } name, CopiedOperand: { } computed }
                        && ValueType(clause) is { } letType:
                    var value = Projection(
                        new("Let", clause.LocalNames[0], letType),
                        visible,
                        computed,
                        clause.MappedLocation,
                        QueryResult(clause, letType, computed));
                    if (value is null)
                    {
                        return null;
                    }
                    var local = Parameter(name, letType, clause.MappedLocation) with
                    {
                        Declaration = clause.LocalDeclarations[0]
                    };
                    var rest = Tail(index + 1, value, local, visible);
                    return rest is null
                        ? null
                        : AddSequence("Then", current, parameter, rest, (clause.MappedLocation, clause.MappedLocation));
                case Let:
                    RejectComputedValue(clause);
                    return null;
                case Where when clause.FlowChildren.Count == 1:
                    var check = Lower(clause.FlowChildren[0], Unit, visible);
                    if (check is null)
                    {
                        return null;
                    }
                    var kept = AddSequence(
                        "Do",
                        current,
                        parameter,
                        check,
                        (clause.MappedLocation, clause.MappedLocation));
                    return Tail(index + 1, kept, parameter, outer);
                default:
                    return null;
            }
        }
    }

    private string? ActionValueType(PlanOperationInfo node)
        => (node as ContinuationOperationInfo)?.AuthoredOperands?.ActionType ?? ValueType(node.FlowChildren[1]);
}
