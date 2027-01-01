using System.Globalization;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis.Text;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Generators;

internal sealed partial class PlanLowering
{
    // Leave room below the compiler's metadata name limit even for very long operands.
    private const int MaxPaddedChildWidth = 512;

    private CallTarget GetTarget(PlanOperationInfo node, TextSpan site, string result, string? childType = null)
    {
        if (node.Call is { IsInvalid: true } invalid)
        {
            _links[invalid.Step] = site;
            return new("CallAsync", Step(result));
        }
        if (node.CallTarget is not { } target)
        {
            return new("CallAsync", Step(result));
        }
        var rejected = target.Rejection ?? (target.OpenResult == result ? "unresolved factory construction" : null);
        if (rejected is { } reason)
        {
            _rejection ??= new(reason, ReadLocation(site))
            {
                Detail = target.RejectedType ?? target.TypeArgumentsExample
            };
        }
        var expectedFactory = target.FactoryResult is { } expected ? Substitute(expected) : null;
        var contractStepType = target.ContractStepType is { } contractType ? Substitute(contractType) : null;
        var serviceOwner = target.HasLocalServices ? contractStepType : null;
        var leafPlan = target.LeafPlan is { } leaf ? Substitute(leaf) : null;
        if (target.StepType is not { } step)
        {
            return new("CallAsync", Step(result), ExpectedFactory: expectedFactory)
            {
                ServiceOwner = serviceOwner,
                LeafPlan = leafPlan,
                ContractStepType = contractStepType
            };
        }
        if (target.LocalLink is { } link)
        {
            _links[link] = site;
        }
        var name = Substitute(step);
        var factory =
            target.SharedPlan is null ? "CallAsync"
            : target.LocalLink is { } local
            && record is RecursiveRecordGenerationInfo recursive
            && recursive.Members.Contains(local)
                ? "CallRecursive" : "Call";
        return new(
            factory,
            name,
            target.SharedPlan is { } shared ? $", static () => {Substitute(shared)}.__FoamSharedPlan" : "",
            expectedFactory)
        {
            // Among the leaves, only a synchronous one is called by its own type.
            IsSynchronous = target.SharedPlan is null,
            ServiceOwner = serviceOwner,
            LeafPlan = leafPlan
        };

        string Substitute(string value)
            => value
                .Replace(PlanNodeCallTargetInfo.ChildType, childType ?? result)
                .Replace(PlanNodeCallTargetInfo.ResultType, result);
    }

    private string? ValueType(PlanOperationInfo node)
    {
        if (node.ComputedType is { } inferred)
        {
            return inferred.Type;
        }

        // The type of a failure is its error, and the one of a provided scope is its resource.
        var type =
            node.FlowKind == When
                ? Unit
                : node.ValueType ?? (node.FlowKind is Fail or Provide ? null : node.OperationType);
        if (node.FlowKind == Ok
            && type is not null
            && source.AnnotationsEnabled
            && node.ExpressionOperands is { } ok)
        {
            return ComputedPlanTypes.ReadExplicitOkType(type, ok.IsExplicitNullableOk);
        }
        if (type is not null && node.FlowKind == Sequence && node.HasSuppressedSelect)
        {
            return type.TrimEnd('?');
        }
        return type;
    }

    private static TextSpan? ExpressionSpan(PlanOperationInfo node)
        => node.Site is { Start: >= 0, Length: > 0 } expression
            ? new TextSpan(expression.Start, expression.Length)
            : null;

    private LoweredNode WriteCall(
        PlanOperationInfo node,
        string type,
        IReadOnlyList<Slot> scope,
        OperandInfo expression)
    {
        var target = GetTarget(node, expression.Span, type);
        var typeArguments = (node as CallOperationInfo)?.PrivateTypeArguments;
        if (node.IsMethodGroup)
        {
            var argument = scope[scope.Count - 1];
            Slot[] operands = [argument];
            var privateCall = node.Call is { Step.PrivateOwnerArity: not null };
            var factory = Helper(
                new("Call", node.Call?.Step.Name ?? type, target.ReturnType),
                expression,
                operands,
                privateCall
                    ? default
                    : new($"((global::System.Func<{argument.Type}, {target.ReturnType}>)", $")({argument.Name})"),
                privateCall
                    ? $"{PrivateCompositionNames.Factory(node.Call!.Step.Name)}{typeArguments}({argument.Name})"
                    : null);
            return EmitCall(node, type, target, factory);
        }
        return EmitCall(node, type, target, CallFactory(node, type, scope, expression, target));
    }

    private ScopedCompute CallFactory(
        PlanOperationInfo node,
        string type,
        IReadOnlyList<Slot> scope,
        OperandInfo expression,
        CallTarget target)
        => Function(
            new("Call", node.Call?.Step.Name ?? node.FlowName ?? type, target.ReturnType),
            scope,
            expression,
            CallBoundary(node),
            node.Call is { Step.PrivateOwnerArity: not null } call && node.CallTarget?.PrivateCallName is { } name
                ? RewriteMappedCall(
                    expression.Span,
                    [
                        new(
                            name,
                            PrivateCompositionNames.Factory(call.Step.Name)
                                + (node as CallOperationInfo)?.PrivateTypeArguments)
                    ],
                    name.End)
                : null);

    // Foam names an inferred type argument from the input compilation, which can lose a nullable
    // annotation that C# infers for the copied call. Execute's authored call reports real mismatches.
    private ExpressionAffixes CallBoundary(PlanOperationInfo node)
        => source.WarningsEnabled
        && node.Call?.Step.Arity > 0
        && node.ExpressionOperands is { IsInvocation: true, TypeArgumentCount: 0 }
            ? new("((", "))!")
            : default;

    private LoweredNode EmitCall(
        PlanOperationInfo node,
        string type,
        CallTarget target,
        ScopedCompute factory,
        string? declaredValue = null)
    {
        var boundary =
            type == record.Contract.Value
            && record.Contract.ResultType is { IsReferenceType: true } or { IsTypeParameter: true }
            && ValueType(node) is { } actual
            && actual.Length == type.Length + 1
            && actual.EndsWith("?", StringComparison.Ordinal)
            && actual.StartsWith(type, StringComparison.Ordinal);
        var callType = declaredValue ?? (boundary ? ValueType(node)! : type);
        var call = new CallNode(node, target, callType, factory) { Number = CallNumber(node) };
        var emitted = Add(call);
        if (callType == type || !call.HasCompiledForm)
        {
            return emitted;
        }

        // The authored return conversion already reports the annotation mismatch.
        // Adapt the node's static type without inserting another execution node.
        return Add(boundary ? new ConvertedNode(type, emitted) : new CastNode(type, emitted));
    }

    private LoweredNode? WriteWrapper(
        PlanOperationInfo node,
        string type,
        IReadOnlyList<Slot> scope,
        ExpressionOperandsInfo call)
        => PrepareWrapper(node, type, scope, call, PrepareContinuation.Identity(type));

    private LoweredNode? PrepareWrapper(
        PlanOperationInfo node,
        string type,
        IReadOnlyList<Slot> scope,
        ExpressionOperandsInfo call,
        PrepareContinuation next)
    {
        if (node.FlowChildren is not { Count: 1 }
            || ValueType(node.FlowChildren[0]) is not { } childType
            || ExpressionSpan(node.FlowChildren[0]) is not { } calleeSite)
        {
            return null;
        }
        var transparentSite = node.FlowChildren[0].TransparentResultSpan;
        var childSite = transparentSite ?? calleeSite;
        var preceding = call.Arguments.Where(argument => argument.Span.End <= childSite.Start).ToArray();
        return CaptureArguments(0, scope, []);

        LoweredNode? CaptureArguments(int index, IReadOnlyList<Slot> current, WrapperArgument[] captured)
        {
            if (index == preceding.Length)
            {
                if (node.CallTarget is { Rejection: not null } binding)
                {
                    // No type argument can be written for a value whose type has no name.
                    RejectComputedValue(node.FlowChildren[0]);
                    var site = call.Expression.Span;
                    // An unresolved child can be the reason the outer wrapper could not bind.
                    for (var child = node.FlowChildren[0]; ; child = child.FlowChildren[0])
                    {
                        if (child.CallTarget
                                is
                            {
                                Rejection: "verified factory type arguments"
                                        or "unverified imported wrapper construction"
                            } inner
                            && ExpressionSpan(child) is { } innerSite)
                        {
                            binding = inner;
                            site = innerSite;
                        }
                        if (child.FlowKind != Wrapper || child.FlowChildren.Count != 1)
                        {
                            break;
                        }
                    }
                    // A preceding child can be a typed capture instead of a linked plan node.
                    var capture = semantics.Captures.FirstOrDefault(item =>
                        item.UnwritableSpan is { } invalid && invalid != site && site.Contains(invalid)
                    );
                    _rejection ??= capture.UnwritableSpan is { } span
                        ? RejectCapture(capture, span)
                        : new(binding.Rejection, ReadLocation(site))
                        {
                            Detail = binding.RejectedType ?? binding.TypeArgumentsExample
                        };
                    return null;
                }

                return Prepare(
                    node.FlowChildren[0],
                    childType,
                    current,
                    new(next.Type, (prepared, inner) => PrepareCall(inner, prepared, captured)));
            }
            var argument = preceding[index];
            // Only preceding arguments become separate typed captures.
            if (argument.Typed is { UnwritableSpan: { } invalidSpan } invalid)
            {
                _rejection ??= RejectCapture(invalid, invalidSpan);
                return null;
            }
            if (argument.Typed?.Type is not { } argumentType)
            {
                return null;
            }
            return Capture(
                current,
                new(argumentType, node.MappedLocation) { IsDynamic = argument.Typed is { IsDynamic: true } },
                Function(new("Argument", node.Call?.Step.Name ?? type, argumentType), current, argument),
                (slot, inner, _) => CaptureArguments(index + 1, inner, [.. captured, new(argument.Span, slot)]));
        }

        LoweredNode? PrepareCall(IReadOnlyList<Slot> scope, PreparedOperand prepared, WrapperArgument[] preceding)
        {
            if (prepared(scope) is not { } child)
            {
                return null;
            }
            var invoke = AddInvoke(child, childType, node.FlowChildren[0].MappedLocation);
            var parameter = Parameter(UniqueChildName(), Step(childType), node.FlowChildren[0].MappedLocation);
            TextSpan[] replaced = [.. preceding.Select(static item => item.Span), childSite];
            var reads = Reads(call.Expression.Span, scope, replaced);
            RejectHiddenVariable(call.Expression, reads, replaced);
            Slot[] inner = [.. scope, parameter];
            var site = call.Expression.Span;
            if (!site.Contains(childSite))
            {
                return null;
            }
            Slot[] arguments = [.. reads, .. preceding.Select(static item => item.Slot), parameter];
            var declaredValue = ExplicitOkWrapperValue(node, call);
            // The deferred child is already an IStep with the inner plan's annotation. Use the authored
            // conversion's annotation in the copy so it does not warn about the synthetic interface.
            var enclosingType = call
                .Arguments.FirstOrDefault(argument => argument.Span != calleeSite && argument.Span.Contains(calleeSite))
                ?.Typed?.Type;
            var convertedChild =
                enclosingType is not null
                && enclosingType != parameter.Type
                && ComputedPlanTypes.WithoutNullability(enclosingType)
                    == ComputedPlanTypes.WithoutNullability(parameter.Type)
                    ? enclosingType
                    : null;
            var helperChild = parameter with
            {
                Type = convertedChild ?? (declaredValue is null ? parameter.Type : Step(declaredValue))
            };
            var parenthesize = transparentSite is null && node.FlowChildren[0].HasParenthesizedSuppression;
            var childWidth = childSite.Length - (parenthesize ? 2 : 0);
            if (node.FlowChildren[0].FlowKind != Ok
                && node.Call?.Step.Arity > 0
                && childSite.Length <= MaxPaddedChildWidth
                && childWidth > parameter.Name.Length
                && _text.Lines.GetLineFromPosition(childSite.Start).End >= childSite.End)
            {
                helperChild = helperChild with { Name = PadChildName(parameter.Name, childWidth) };
            }
            var span = _text.Lines.GetLinePositionSpan(site);
            var changes = new TextChange[preceding.Length + 1];
            for (var index = 0; index < preceding.Length; index++)
            {
                var item = preceding[index];
                changes[index] = new(item.Span, item.Slot.Name);
            }
            // In '(child)!', a bare identifier followed by ')' and '!' can parse as a cast.
            var replacement = parenthesize ? $"({helperChild.Name})" : helperChild.Name;
            changes[preceding.Length] = new(childSite, replacement);
            var construction = RewriteMappedCall(site, changes, call.FirstTokenEnd);
            var target = GetTarget(node, site, type, childType);
            var helper = UniqueName(HelperPrefix + "Call_" + ShortName(node.Call?.Step.Name ?? type));
            // Inference can widen a wrapper's result through a sibling argument, and the plan's type of a choice
            // omits the annotation of an explicit Ok<T?>. The return to the generated capture must not introduce
            // another conversion warning.
            var resultBoundary =
                declaredValue is null
                && node.Call?.Step.Arity > 0
                && source.WarningsEnabled
                && call is { IsInvocation: true, TypeArgumentCount: 0 }
                && (
                    convertedChild is not null
                    || target.ReturnType.EndsWith($"<{childType}?>", StringComparison.Ordinal)
                    || call.Arguments.Count > 1
                        && (type != record.Contract.Value || type.EndsWith("?", StringComparison.Ordinal)));
            var inputs = PrivateInputs(call.Expression, arguments, out var nullFacts, replaced);
            arguments[arguments.Length - 1] = helperChild;
            var parameters = HelperParameters(arguments.Select(DeclareCopy), inputs);
            arguments[arguments.Length - 1] = parameter;
            _helpers.Add(
                new(
                    $"private {target.ReturnType} {helper}{HelperTypeParameters}({parameters}){HelperConstraints}",
                    DirectiveSpan(span, inclusiveEnd: true),
                    resultBoundary ? $"(({construction}))!" : construction)
                {
                    ExpressionOffset = resultBoundary ? 2 : 0,
                    NullFacts = nullFacts
                });
            // Null forgiveness belongs at the synthetic step boundary. Nothing in the copied call is suppressed.
            var create =
                convertedChild is null && declaredValue is null
                    ? ComputeHelper(helper, arguments, inputs)
                    : ComputeHelperCall(
                        helper,
                        arguments,
                        inputs,
                        arguments.Select(
                            (argument, index) => ReadArgument(argument) + (index == arguments.Length - 1 ? "!" : "")));
            var capture = Capture(
                inner,
                CaptureAt(target, node.MappedLocation),
                create,
                (wrapper, visible, constructionNode) =>
                {
                    var callTarget =
                        node.ChildInputIndex >= 0 && target.Plan.Length != 0
                            ? target with { ChildArgument = (node.ChildInputIndex, parameter.Field, constructionNode) }
                            : target;
                    return next.Apply(
                        _ => EmitCall(node, type, callTarget, Compute(Read(wrapper), wrapper), declaredValue),
                        visible);
                });
            return capture is null
                ? null
                : AddSequence("Then", invoke, parameter, capture, (node.MappedLocation, node.MappedLocation));
        }
    }

    private string UniqueChildName()
    {
        var name = UniqueName(PlanNodeSourceInfo.ChildName);
        while (source.ChildNames.Contains(name))
        {
            name = UniqueName(PlanNodeSourceInfo.ChildName);
        }
        return name;
    }

    private string PadChildName(string name, int width)
    {
        // The padded name is local to the helper. Do not reserve it in the plan's name pool.
        var candidate = name.PadRight(width, '_');
        for (var index = 0; source.ChildNames.Contains(candidate); index++)
        {
            var suffix = index.ToString(CultureInfo.InvariantCulture);
            if (name.Length + suffix.Length > width)
            {
                return name;
            }
            candidate = name.PadRight(width - suffix.Length, '_') + suffix;
        }
        return candidate;
    }

    private string? ExplicitOkWrapperValue(PlanOperationInfo node, ExpressionOperandsInfo call)
    {
        // A generated wrapper's declared child and result are IStep<T>, with T first.
        // An authored Result<T> boxes to that interface. The deferred child is already
        // an interface, so its signature must use the wrapper's annotation instead.
        if (node.ChildInputIndex < 0
            || node.Call?.Step.Arity is not (1 or 2)
            || node.FlowChildren[0].FlowKind != Ok
            || !source.AnnotationsEnabled)
        {
            return null;
        }

        return call.TypeArgumentCount == node.Call.Step.Arity ? call.FirstTypeArgument : null;
    }

    private PlanNodeRejectionInfo RejectCapture(PlanNodeTypedExpressionInfo capture, TextSpan span)
    {
        if (capture.TypeRejection is { } type)
        {
            return new(type.Reason, ReadLocation(span)) { Detail = type.Name };
        }
        var reason = capture.TypeArgumentsExample is not null
            ? "verified factory type arguments"
            : "unverified imported wrapper construction";
        return new(reason, ReadLocation(span)) { Detail = capture.TypeArgumentsExample };
    }

    private sealed record WrapperArgument(TextSpan Span, Slot Slot);
}
