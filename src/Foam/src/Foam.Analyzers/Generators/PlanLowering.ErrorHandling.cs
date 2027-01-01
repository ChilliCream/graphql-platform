using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis.Text;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Generators;

internal sealed partial class PlanLowering
{
    private LoweredNode? WriteWholeRecovery(
        PlanOperationInfo node,
        string type,
        IReadOnlyList<Slot> scope,
        PreparedOperand source)
    {
        if (node.LocalNames.Count != 1 || source(scope) is not { } first)
        {
            return null;
        }
        var slot = Parameter(CSharpIdentifier.Escape(node.LocalNames[0]), FailureType, node.MappedLocation) with
        {
            Declaration = node.LocalDeclarations[0],
            SourceErrors = node.SourceErrors
        };
        var handler = node.FlowChildren[1];
        Slot[] inner = [.. scope, slot];
        var isMap = node.Form == PlanForm.WholeMapError;
        var body = isMap
            ? WriteErrorTranslation(handler, node.CopiedOperand, type, inner)
            : Lower(handler, type, inner);
        return body is null
            ? null
            : AddFallback(type, first, new(slot, body, handler.MappedLocation), node.MappedLocation, readmit: !isMap);
    }

    private LoweredNode? WriteErrorTranslation(
        PlanOperationInfo handler,
        OperandInfo? operand,
        string type,
        IReadOnlyList<Slot> scope)
    {
        var failure = scope[scope.Count - 1];
        if (handler.FlowKind == FailureRead && handler.FlowName == failure.Name.TrimStart('@'))
        {
            return AddFailure(type, Compute(Read(failure), failure), handler.MappedLocation);
        }

        // MapError translates an outcome, not a step. Keep all choices inside the Fail callback
        // so neither executor admits the selector or its arms as separate steps.
        var changes = new List<TextChange>();
        var copiedOffsets = new Dictionary<int, int>();
        var capturedReads = new List<Slot>();
        string? selector = null;
        string? union = null;
        var originalFailure = UniqueName("__foamOriginalFailure");
        List<SwitchOperandsInfo>? errorSwitches = null;
        if (operand is null || !Rewrite(handler))
        {
            return null;
        }

        (string Local, string[] Spans)? rethrowSites = errorSwitches is { Count: > 1 }
            ? MarkErrorSwitches(errorSwitches, changes)
            : null;
        var text = RewriteMappedExpression(
            operand.Span,
            changes.OrderBy(static change => change.Span.Start),
            copiedOffsets: copiedOffsets);
        var compute = ChoiceFunction(
            "MapError",
            FailureType,
            scope,
            operand,
            text,
            failure,
            selector,
            union,
            originalFailure,
            errorSwitches?[0].Keyword,
            rethrowSites,
            capturedReads,
            [.. changes.Select(static change => change.Span)],
            copiedOffsets);
        return AddFailure(type, compute, handler.MappedLocation);

        bool Rewrite(PlanOperationInfo node)
        {
            if (node.Form == PlanForm.Pattern)
            {
                return Rewrite(node.FlowChildren[node.FlowChildren.Count - 1]);
            }
            if (node.Site is not { Start: >= 0, Length: > 0 } site)
            {
                return false;
            }
            var span = new TextSpan(site.Start, site.Length);
            if (node.FlowKind == FailureRead)
            {
                if (node.FlowName == failure.Name.TrimStart('@'))
                {
                    changes.Add(new(span, originalFailure));
                }
                else if (scope.LastOrDefault(slot =>
                        slot.Type == FailureType && slot.Name.TrimStart('@') == node.FlowName
                    ) is
                { } captured)
                {
                    capturedReads.Add(captured);
                    changes.Add(
                        new(
                            span,
                            $"global::Foam.StepRuntime.TranslateMappedError({captured.Name}.Value, {originalFailure})"));
                }
                else
                {
                    return false;
                }
                return true;
            }
            if (node.Form == PlanForm.MappedErrorThrow)
            {
                if (span == operand.Span)
                {
                    // A throw expression is legal in a switch or conditional, but not after return.
                    const string test = "true ? ";
                    copiedOffsets.Add(span.Start, test.Length);
                    changes.Add(new(span, test + _text.ToString(span) + " : default"));
                }
                return true;
            }
            if (node is
                {
                    FlowKind: Fail,
                    Form: PlanForm.MappedError or PlanForm.ConvertedMappedErrorArm,
                    ExpressionOperands.Expression: { } value
                })
            {
                if (node.Form == PlanForm.MappedError)
                {
                    var operationType = node.OperationType;
                    WriteErrorType("MappedError", operationType == FailureType ? node.FlowName : operationType, span);
                }

                // Keep the arm sequence point at the helper call and exact columns in the copied operand.
                var prefix = "global::Foam.StepRuntime.TranslateMappedError(";
                var suffix = $"), {originalFailure})";
                var suppressed = (value.Flags & OperandFlags.SuppressedNull) != 0;
                if (node.Form == PlanForm.ConvertedMappedErrorArm)
                {
                    // A constructor argument uses implicit conversions, unlike a cast. The
                    // one-field value tuple is only a target type; it is never boxed.
                    prefix += $"new global::System.ValueTuple<{node.OperationType}>(";
                    prefix += suppressed ? "(" : "((";
                    suffix = suppressed ? ")).Item1" : "))!).Item1";
                    suffix += $", {originalFailure})";
                }
                else if (node.OperationType is not { } errorType)
                {
                    prefix += "(object?)(";
                }
                else if (suppressed)
                {
                    prefix += $"({errorType})(";
                }
                else
                {
                    // Restore target typing without nullable cast warnings; the helper checks for null.
                    prefix += $"({errorType})(((";
                    suffix = $"))!), {originalFailure})";
                }

                copiedOffsets.Add(span.Start, prefix.Length);
                changes.Add(new(span, prefix + _text.ToString(span) + suffix));
                return true;
            }
            if (node.FlowKind != Choice)
            {
                return false;
            }
            if (node is ChoiceOperationInfo { FailureBinding: not null })
            {
                if (selector is null)
                {
                    (selector, union) = SourceUnion(failure);
                }
                if (node is ChoiceOperationInfo { SwitchOperands: { } errorSwitch })
                {
                    (errorSwitches ??= []).Add(errorSwitch);
                }
            }
            return node.FlowChildren.All(Rewrite);
        }
    }

    private (string Local, string[] Spans) MarkErrorSwitches(
        List<SwitchOperandsInfo> switches,
        List<TextChange> changes)
    {
        var local = UniqueName("__foamErrorSwitch");
        var spans = new string[switches.Count];
        var file = LineDirectiveFile(source.Path);
        for (var i = 0; i < switches.Count; i++)
        {
            var match = switches[i];
            spans[i] = SwitchKeywordSpan(match.Keyword);
            var subject = match.Subject.Span;
            var first = DirectiveSpan(
                _text.Lines.GetLinePositionSpan(TextSpan.FromBounds(subject.Start, match.SubjectFirstTokenEnd)),
                inclusiveEnd: true);
            // Keep the original switch and its static selector type so C# still checks coverage.
            // Map the opening token to the old start so the suppressor still matches the copy.
            changes.Add(new(new(subject.Start, 0), $"\n#line {first} 1 \"{file}\"\n("));
            changes.Add(new(new(subject.End, 0), FormattableString.Invariant($", {local} = {i}).Item1")));
        }
        return (local, spans);
    }
}
