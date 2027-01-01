using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis.Text;
using static Foam.Analyzers.AnalyzerResources;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Analysis;

internal sealed partial class PlanAnalysis
{
    private HashSet<StepIdentityInfo>? _checkedPrivateBodies;
    private HashSet<(StepIdentityInfo, int)>? _visitedPrivateBodies;
    private List<StepBinding>? _privateCalls;
    private HashSet<(StepIdentityInfo Owner, CountedAnswerInfo Answer)>? _privateAnswers;
    private int _privateDepth;
    private int _privateVisits;
    private bool _reportedPrivateWalkLimit;
    private HashSet<StepIdentityInfo>? _privateNestingLimits;

    internal FlowResult? AnalyzePrivateCall(
        CallOperationInfo call,
        StepContract contract,
        FlowState caller,
        Region region)
    {
        if (_privateBodies is null || call.PrivateComposition is not { } identity)
        {
            return null;
        }
        const int maxDepth = 128;
        const int maxVisits = 8192;
        if (call.PrivateConstruction == PrivateCompositions.ConstructionLimitExceeded
            || _privateDepth >= maxDepth
            || ++_privateVisits > maxVisits)
        {
            if (_reportedPrivateWalkLimit)
            {
                return FlowResult.Leaf(Unknown);
            }
            _reportedPrivateWalkLimit = true;
            var operation = _state.ContainingStep.Contract.DisplayName;
            return _state.Reject(
                FoamDiagnosticBuilder
                    .Create(Errors.NestingLimit, call.Location)
                    .Step(operation)
                    .What(
                        string.Format(
                            PlanAnalysis_AnalyzePrivateCall_Limit,
                            operation,
                            maxDepth,
                            maxVisits,
                            PrivateCompositions.ConstructionLimit)));
        }
        var (callee, types) = _privateBodies.Find(identity, call.PrivateConstruction);
        if (callee?.Owner.Body is not { } body)
        {
            return Reject(Errors.UnrecognizedPlanConstruct, PlanAnalysis_AnalyzePrivateCall_Unavailable);
        }

        contract = callee.Owner.Contract;
        var previous = _state.Plan;
        var previousTypes = _linkedTypes;
        var previousCall = _state.PrivateCall;
        var path = previousCall ?? call.Location;
        var state = caller.EnterBody(body.Writes, path);
        foreach (var captured in body.CapturedInputs)
        {
            var value = caller.Lookup(new ValueReference("this." + captured.Name));
            state.AddInput(captured.Name, value ?? new FlowValue(captured.Type, valueType: captured.StaticType));
        }
        var values = new FlowValue?[contract.Inputs.Count];
        for (var i = 0; i < call.Arguments.Count; i++)
        {
            var argument = call.Arguments[i];
            if (contract.FindInput(argument, i, out var index) is not null)
            {
                values[index] = ReadValue(argument.Value, argument.Variable, caller);
            }
        }
        for (var i = 0; i < values.Length; i++)
        {
            var input = contract.Inputs[i];
            var value = values[i];
            var parameter = AsDeclaredValue(value, input.Type, input.StaticType);
            if (state.HasResultChecks
                && value is not null
                && (
                    value.Type == input.Type
                    || value.ResultElement is not null
                        && ForEachTypes.KeepsCollectedItems(value.CertainType, input.StaticType)
                    || KeepsTupleItemTypes(value, input.StaticType)))
            {
                state.AliasResultChecks(value, parameter);
            }
            state.AddParameter(new(input.Name, body.ParameterOffsets[i]), parameter);
        }

        // Only reachable calls replace standalone proof checks; even dead calls contribute private condition names.
        if (!_state.IsUnreachableRecovery && !_state.IsUnreachableContinuation)
        {
            (_checkedPrivateBodies ??= []).Add(identity);
        }
        if ((_visitedPrivateBodies ??= []).Add((identity, call.PrivateConstruction)))
        {
            (_privateCalls ??= []).AddRange(callee.Calls);
        }

        _privateDepth++;
        _state.Plan = callee;
        _state.PrivateCall = path;
        _linkedTypes = types;
        var diagnosticStart = _state.Diagnostics.Count;
        FlowResult result;
        try
        {
            result = _recovery.AnalyzePrivateBody(body.Root, state, region);
        }
        finally
        {
            _privateDepth--;
            _state.Plan = previous;
            _state.PrivateCall = previousCall;
            _linkedTypes = previousTypes;
        }
        for (var i = diagnosticStart; i < _state.Diagnostics.Count; i++)
        {
            _state.Diagnostics[i] = _state.Diagnostics[i] with { PrivateBodySite = true };
        }

        if (result.CanSucceed)
        {
            caller.Adopt(state);
        }
        var returned = result.Value;
        result.Value = AsDeclaredValue(returned, contract.Value, contract.ResultType);
        if (result.Value.Identity != returned.Identity
            && returned.TupleItems is { } items
            && contract.ResultType is { } type
            && returned.CertainType == contract.Value
            && items.Length == type.Arguments.Count
            && items
                .Select((item, i) => item.StaticType?.IsSameType(type.Arguments[i]) == true)
                .All(static same => same))
        {
            result.Value = new FlowValue(contract.Value, valueType: type)
            {
                HasDeclaredType = true,
                TupleItems = items
            };
        }
        if (result.CanSucceed
            && caller.HasResultChecks
            && (returned.Type == contract.Value || KeepsTupleItemTypes(returned, contract.ResultType)))
        {
            caller.AliasResultChecks(returned, result.Value);
        }
        // Only flow is inlined. The runtime still invokes the independently lowered private body.
        result.Node = FlowOperationInfo.Create(Call, contract.DisplayName, default);
        return result;

        FlowResult Reject(Microsoft.CodeAnalysis.DiagnosticDescriptor descriptor, string message)
            => _state.Reject(
                FoamDiagnosticBuilder.Create(descriptor, call.Location).What(string.Format(message, contract.Name)));
    }

    private static FlowValue AsDeclaredValue(FlowValue? value, string name, FlowTypeInfo? type)
        => value?.StaticType is { } source && type is not null && source.CanPassTo(type)
            ? value.WithDeclaredType(type)
            : new FlowValue(name, valueType: type) { HasDeclaredType = true };

    private static bool KeepsTupleItemTypes(FlowValue value, FlowTypeInfo? target)
    {
        if (value.ResultTupleItems is not { } items
            || target is null
            || TupleItems.Types(target.DisplayName, items.Length) is null)
        {
            return false;
        }

        var arguments = target.Arguments;
        for (var i = 0; i < items.Length; i++)
        {
            // ValueTuple stores the eighth and later elements in its Rest argument.
            var index = i % 7;
            if (i > 0 && index == 0)
            {
                arguments = arguments[7].Arguments;
            }
            var expected = arguments[index];
            var item = items[i];
            if (item.ResultCheckType?.IsSameType(expected) != true
                && !(
                    item.ResultElement is not null
                    && item.CertainType == expected.DisplayName
                    && ForEachTypes.KeepsCollectedItems(item.CertainType, expected))
                && !KeepsTupleItemTypes(item, expected))
            {
                return false;
            }
        }
        return true;
    }

    private void CountAnswer(TextSpan test, AnswerProof proof)
    {
        var testing = _state.Plan.Owner.Contract.Identity;
        if (proof.MethodOwner is { } defining && defining != testing)
        {
            // Recheck the test and the proving call in their own authored methods.
            Remember(testing, new(test, Call: null));
            Remember(defining, new(default, proof.MethodCall));
        }
        else
        {
            Remember(testing, new(test, proof.MethodCall));
        }

        void Remember(StepIdentityInfo owner, CountedAnswerInfo answer)
        {
            if (owner.PrivateOwnerArity is not null && _privateBodies is not null)
            {
                (_privateAnswers ??= []).Add((owner, answer));
            }
            else if (!_state.CountedAnswers.Contains(answer))
            {
                _state.CountedAnswers.Add(answer);
            }
        }
    }
}
