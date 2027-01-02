using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Checks call bindings and applies the callee's contract around any child computation.
/// </summary>
internal sealed class CallAnalysis(
    PlanAnalysisState analysis,
    PlanAnalysis walker,
    ConditionAnalysis conditions,
    ResourceAnalysis resources,
    RecoveryAnalysis recovery)
{
    public FlowResult AnalyzeCall(CallOperationInfo operation, FlowState state, Region region)
    {
        if (operation.HasAuthoredBindingError)
        {
            return UnknownCallResult();
        }
        var binding = analysis.Plan.GetBinding(operation);
        var contract = binding.Contract;
        var call = operation.Source ?? operation.Name ?? contract?.Name ?? "call";
        if (contract is null)
        {
            if (operation.BindingDiagnostic?.DescriptorId == Errors.PrivateMethodUsage.Id
                && analysis.ContainingStep.Contract.HasChild)
            {
                state.VisitUnknownChild();
            }
            return AnalyzeUnboundCall(operation, call, binding);
        }
        if (operation is { IsHiddenByMember: true, HiddenOperation: { } member })
        {
            return RejectHiddenByMember(
                operation,
                call,
                member,
                ConditionAnalysis.CannotTakeVariable(operation, contract, state) ? null : contract);
        }
        if (operation.HiddenOperation is { } hidden
            && (
                operation.IsRejectedByHidingStep
                || operation.CanFallBackToFlow && ConditionAnalysis.CannotTakeVariable(operation, contract, state)))
        {
            analysis.Diagnostics.Add(conditions.ReportRejectedByHidingStep(operation, contract, hidden));
            return UnknownCallResult();
        }

        analysis.HasUnreliableErrors |= contract.HasUnreliableErrors;
        if (contract.ConditionNameCollision is { } collision)
        {
            return analysis.Reject(
                TypeNameDiagnostic.BuildCollision(
                    operation.Location,
                    analysis.Plan.Owner.Contract.DisplayName,
                    collision));
        }
        if (contract.IsPlanUnavailable)
        {
            if (contract.PrivateOwnerArity is not null
                && analysis.ContainingStep.Contract.HasChild)
            {
                state.VisitUnknownChild();
            }
            return AnalyzeInvalidCall(operation, contract, state);
        }

        foreach (var error in contract.ErrorTypes)
        {
            if (error.AccessScopes.Count != 0 && !CanAccessError(analysis.Plan.Owner, error))
            {
                return analysis.Reject(
                    TypeNameDiagnostic.Build(
                        operation.Location.ToLocation(),
                        analysis.Plan.Owner.Contract.DisplayName,
                        TypeNameDiagnostic.Inaccessible,
                        error.Name));
            }
        }

        if (walker.AnalyzePrivateCall(operation, contract, state, region) is { } expanded)
        {
            return expanded;
        }

        contract = OpenConditions.Close(operation, binding, state, out var unknownConditions)!;
        // FOAM206 rejects a method group of a generic step in the same project without a type argument.
        if (operation is { IsFactoryMethodGroup: true, FactoryArity: null }
            && !binding.Imported)
        {
            unknownConditions = [];
        }
        var scope = resources.CheckCall(operation, contract, state, region);
        analysis.IncludeDiagnostics(scope.Diagnostics);
        var constructedResult = ConditionAnalysis.FindConstructedTypes(operation, contract)?.Result;
        var result = CreateCallResult(contract, constructedResult, operation.Location, binding.Imported);
        if (operation.FactoryArity is not null && constructedResult is not null)
        {
            // The author wrote the type arguments, so C# has nothing to guess.
            result.Value = result.Value.WithDeclaredType();
        }
        else if (constructedResult is null
            && ConditionAnalysis.FindArgumentType(operation, contract, contract.ResultType, state) is { } type)
        {
            result.Value = result.Value.WithLinkedType(type);
        }
        var declaredResultType = result.Value.StaticType;
        if (contract.HasOpenErrorContract
            || (contract.MessageErrorSource & (MessageErrorSource.UnknownCall | MessageErrorSource.ObjectArm)) != 0)
        {
            result.MessageErrorSource |= MessageErrorSource.UnknownCall;
            if (analysis.ContainingStep.Shape.Message is not null)
            {
                result.UnknownErrorCall = operation.Source ?? analysis.AuthoredText(operation.Location) ?? call;
            }
        }
        if (!binding.Imported && analysis is RecursivePlanAnalysisState recursion)
        {
            result.CanSucceed = recursion.Context.CanSucceed(contract.Identity);
        }
        var arguments = conditions.CheckArguments(operation, contract, state);
        var needsChildType =
            arguments.NeedsChildType
            || arguments.ChildArgument is not null && unknownConditions.Any(contract.HasChildType);
        var entry = needsChildType ? state.Fork() : state;
        var diagnosticStart = analysis.Diagnostics.Count;
        if (!needsChildType)
        {
            analysis.Diagnostics.AddRange(BuildConditionDiagnostics(operation, contract, unknownConditions, arguments));
        }
        if (arguments.ChildArgument is null && contract.HasChild)
        {
            ReportOmittedChild(operation, contract, call);
        }

        // All requirements apply at entry. A child that checks another
        // argument cannot satisfy a precondition of its own wrapper.
        if (arguments.ChildArgument is { } child)
        {
            var childType = AnalyzeChild(
                operation,
                child.Argument,
                child.InputIndex,
                contract,
                constructedResult,
                state,
                region,
                result,
                binding.Imported);
            result.Node = result.Node with { ChildInputIndex = child.InputIndex };
            if (needsChildType)
            {
                // The facts are still those at entry.
                contract = OpenConditions.Close(operation, binding, entry, out unknownConditions, childType)!;
                arguments = conditions.CheckArguments(operation, contract, entry, childType);
                analysis.Diagnostics.InsertRange(
                    diagnosticStart,
                    BuildConditionDiagnostics(operation, contract, unknownConditions, arguments));
            }
        }
        if (binding.Contract is { HasOpenConditions: true }
            && contract.PrivateConditions.Count > 0)
        {
            (analysis.ClosedPrivateConditions ??= []).UnionWith(contract.PrivateConditions);
        }
        // A postcondition cannot satisfy another argument's precondition on the same call.
        if (arguments.Ensures is { } ensures)
        {
            foreach (var (value, facts, resultOnly) in ensures)
            {
                if (resultOnly)
                {
                    state.EstablishResultCheck(value, facts);
                }
                else
                {
                    state.Establish(value, facts);
                }
            }
        }
        // Only the answer itself proves the fact, so the proof belongs to that value and not to the path.
        if (arguments.AnswerProofs is { } proofs
            && contract is { HasChild: false, Value: "global::System.Boolean" })
        {
            result.Value = result.Value.WithAnswerProofs(proofs);
            analysis.AnswerProofs.AddRange(proofs.Where(static proof => !proof.ResultOnly));
        }
        state.Establish(result.Value, contract.Ensures);
        if (result.CanSucceed
            && !analysis.IsUnreachableContinuation
            && !analysis.IsUnreachableRecovery)
        {
            foreach (var fact in contract.RequiresResult)
            {
                if (analysis.PrivateCall is { } privateCall)
                {
                    var calls = analysis.ResultCheckCalls ??= [];
                    var site = (operation.Location, fact);
                    if (!calls.TryGetValue(site, out var locations))
                    {
                        calls.Add(site, locations = []);
                    }
                    locations.Add(privateCall);
                }
                if (!state.Has(result.Value, fact))
                {
                    state.RequireResult(
                        new(
                            fact,
                            [result.Value.Identity],
                            operation.Location,
                            call,
                            contract.DisplayName,
                            analysis.PrivateCall)
                        {
                            CollectionIterationDepth = declaredResultType?.CollectionIterationDepth ?? 0
                        });
                }
            }
        }
        return result;
    }

    private List<DiagnosticInfo> BuildConditionDiagnostics(
        CallOperationInfo operation,
        StepContract contract,
        IReadOnlyList<string> unknownConditions,
        ConditionAnalysis.ArgumentResult arguments)
    {
        var call = operation.Source ?? operation.Name ?? contract.Name;
        if (arguments.ReportedResults is { } reported)
        {
            (analysis.ReportedResultChecks ??= []).UnionWith(reported);
        }
        return
        [
            .. unknownConditions.Select(condition =>
                FoamDiagnosticBuilder
                    .Create(Errors.OpenConditionType, operation.Location)
                    .Step(contract.DisplayName)
                    .What(string.Format(CallAnalysis_BuildConditionDiagnostics_What, call, condition, contract.Name))
                    .Guide(string.Format(CallAnalysis_BuildConditionDiagnostics_Guide, condition))
                    .Build()
            ),
            .. arguments.Diagnostics ?? [],
            .. conditions.CheckOmittedInputs(operation, contract) ?? []
        ];
    }

    internal static bool CanAccessError(DeclarationInfo owner, ErrorTypeInfo error)
    {
        var identity = owner.Contract.Identity;
        var name = (identity.PrivateOwnerArity is null ? identity : identity.PrivateOwner).GetMetadataName(
            owner.Shape.Group);
        foreach (var scope in error.AccessScopes)
        {
            if (scope.DeclaringType != name
                && (!scope.AllowsDerived || !owner.Body!.BaseTypes.Contains(scope.DeclaringType)))
            {
                return false;
            }
        }

        return true;
    }

    private FlowResult AnalyzeUnboundCall(CallOperationInfo operation, string call, StepBinding binding)
    {
        var step = analysis.Plan.Owner.Contract.DisplayName;
        if (binding.Ambiguous)
        {
            var choices = binding.Candidates;
            var candidates = DiagnosticChoices.List(choices.Select(DiagnosticChoices.Identity));
            var builder = FoamDiagnosticBuilder.Create(Errors.AmbiguousStep, operation.Location).Step(step);
            if (operation.Overload?.Helper is { } method)
            {
                builder.What(string.Format(CallAnalysis_AnalyzeUnboundCall_What, call, step, candidates, method));
            }
            else
            {
                builder
                    .What(string.Format(CallAnalysis_AnalyzeUnboundCall_WhatAmbiguousStep, call, step))
                    .Found(string.Format(CallAnalysis_AnalyzeUnboundCall_Found, candidates));
            }
            analysis.Diagnostics.Add(
                builder
                    .Guide(DiagnosticChoices.QualifyCall(operation, choices))
                    .Avoid(CallAnalysis_AnalyzeUnboundCall_Avoid)
                    .Build()
                    .WithCandidates(choices.Select(DiagnosticChoices.Identity)));
            return UnknownCallResult();
        }
        if (operation.BindingDiagnostic is { } diagnostic)
        {
            analysis.Diagnostics.Add(diagnostic);
            return UnknownCallResult();
        }
        if (operation is { IsHiddenByMember: true, HiddenOperation: { } hidden })
        {
            return RejectHiddenByMember(operation, call, hidden, hiddenStep: null);
        }
        if (operation.BoundStepHelper is { } helper)
        {
            analysis.Diagnostics.Add(
                FoamDiagnosticBuilder
                    .Create(Errors.StepReturningHelper, operation.Location)
                    .Step(step)
                    .What(string.Format(CallAnalysis_AnalyzeUnboundCall_WhatStepReturningHelper, step, helper))
                    .Found(
                        string.Format(
                            CallAnalysis_AnalyzeUnboundCall_FoundStepReturningHelper,
                            call,
                            operation.HelperResultType))
                    .Guide(
                        operation.IsPrivateHelperOnOwner
                            ? string.Format(CallAnalysis_AnalyzeUnboundCall_GuideReturnType, helper)
                            : PlanDiagnosticBuilder_Build_GuideStepHelper)
                    .PlanRejection("step-returning helper", step)
                    .Build());
            return FlowResult.Leaf(PlanOperationKind.Unknown);
        }
        if (operation.FactoryReceiver is not null
            || operation.Extension is not null
            || operation.FactoryName is not null && analysis.Plan.Owner.Body!.Imports.Count != 0)
        {
            return analysis.UnsupportedExpression(
                operation,
                call,
                operation.IsFactoryMethodGroup ? CallAnalysis_AnalyzeUnboundCall_MethodGroup : "InvocationExpression");
        }
        var result = analysis.Reject(
            FoamDiagnosticBuilder
                .Create(Errors.UnknownStep, operation.Location)
                .Step(step)
                .What(string.Format(CallAnalysis_AnalyzeUnboundCall_WhatUnknownStep, call, step))
                .Found(
                    string.Format(
                        CallAnalysis_AnalyzeUnboundCall_FoundUnknownStep,
                        operation.FactoryName ?? operation.Name ?? call))
                .Guide(CallAnalysis_AnalyzeUnboundCall_GuideUnknownStep)
                .Avoid(CallAnalysis_AnalyzeUnboundCall_AvoidUnknownStep));
        result.HasUnknownCalleeErrors = true;
        result.MessageErrorSource = MessageErrorSource.InvalidCallee;
        return result;
    }

    private FlowResult RejectHiddenByMember(
        CallOperationInfo operation,
        string call,
        string hidden,
        StepContract? hiddenStep)
    {
        var step = analysis.Plan.Owner.Contract.DisplayName;
        return analysis.Reject(
            FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, operation.Location)
                .Step(step)
                .What(string.Format(CallAnalysis_RejectHiddenByMember_What, step, call))
                .Found(string.Format(CallAnalysis_RejectHiddenByMember_Found, hidden, step, hidden))
                .Guide(
                    operation.CanStepBehindMemberTakeCall && hiddenStep is not null
                        ? string.Format(
                            CallAnalysis_RejectHiddenByMember_Guide,
                            hidden,
                            DiagnosticChoices.Factory(hiddenStep.Identity),
                            hiddenStep.DisplayName)
                        : string.Format(CallAnalysis_RejectHiddenByMember_GuideHiddenOperation, hidden)));
    }

    private static FlowResult UnknownCallResult()
    {
        var result = FlowResult.Leaf(PlanOperationKind.Unknown);
        result.HasUnknownCalleeErrors = true;
        result.MessageErrorSource = MessageErrorSource.InvalidCallee;
        return result;
    }

    private static FlowResult AnalyzeInvalidCall(CallOperationInfo operation, StepContract contract, FlowState state)
    {
        var value = new FlowValue(contract.Value) { HasUnknownFacts = true };
        var unknown = FlowResult.Leaf(PlanOperationKind.Call, contract.DisplayName, value);
        unknown.HasUnknownCalleeErrors = true;
        unknown.MessageErrorSource = MessageErrorSource.InvalidCallee;
        for (var i = 0; i < operation.Arguments.Count; i++)
        {
            var argument = operation.Arguments[i];
            if (contract.FindInput(argument, i) is { IsChild: true }
                && state.Lookup(argument.Variable) is { IsChild: true })
            {
                state.VisitUnknownChild();
            }
        }
        return unknown;
    }

    private void ReportOmittedChild(CallOperationInfo operation, StepContract contract, string call)
    {
        var child = contract.Inputs.First(static input => input.IsChild);
        analysis.Diagnostics.Add(
            FoamDiagnosticBuilder
                .Create(Errors.OmittedWrapperChild, operation.Location)
                .Step(contract.DisplayName)
                .Input(child.Name)
                .What(string.Format(CallAnalysis_ReportOmittedChild_What, call, child.Name))
                .Found(string.Format(CallAnalysis_ReportOmittedChild_Found, contract.DisplayName))
                .Guide(string.Format(CallAnalysis_ReportOmittedChild_Guide, child.Name))
                .Build());
    }

    // Returns the type of the child's value if it follows from declared types. C# can still guess any other type.
    private FlowTypeInfo? AnalyzeChild(
        CallOperationInfo operation,
        CallArgumentInfo childArgument,
        int inputIndex,
        StepContract contract,
        FlowTypeInfo? constructedResult,
        FlowState state,
        Region region,
        FlowResult result,
        bool imported)
    {
        var nested = new Region(region, default, contract.Supplies, contract.ScopeType, contract.AmbiguousSupply);
        var recovers = contract.RecoversChild || contract.HandledChildErrors.Count != 0;
        var diagnosticStart = analysis.Diagnostics.Count;
        var path = recovers ? state.Fork() : state;
        FlowResult part;
        if (childArgument.Computation is { } child)
        {
            part = walker.Analyze(child, path, nested);
        }
        else
        {
            var variable = new VariableOperationInfo(childArgument.Location, childArgument.Variable)
            {
                ExpressionOperands = childArgument.Operand is { } operand ? new(operand) : null
            };
            var value = path.Lookup(childArgument.Variable);
            part = walker.RecordSite(variable, AnalyzeVariable(variable, value, path, nested));
        }
        // An endless child has no failure that the wrapper could turn into a value.
        var canRecover =
            contract.RecoversChild
            && (
                part.Errors.Count != 0
                || part.HasOpenErrors
                || part.HasUnknownCalleeErrors
                || part.HasOpenErrorContract);
        // A handwritten wrapper may handle child errors without saying so. Only trust an imported one that promises
        // to return the child's value.
        if (analysis is RecursivePlanAnalysisState recursion
            && !canRecover
            && (!imported || contract.PreservesChildValue))
        {
            result.CanSucceed &= part.CanSucceed;
            if (!imported
                && !part.CanSucceed
                && recursion.Context.GetSuccessOnlyErrors(contract) is { } errors)
            {
                result.Errors.ExceptWith(errors);
                foreach (var error in errors)
                {
                    result.ErrorTypes?.Remove(error);
                }
            }
        }
        if (contract.PreservesChildValue)
        {
            // The type of the child can be unknown, and a tuple of the child can have other element names. A generic
            // wrapper takes its type from the child, so the type in its contract can be a guess of C#.
            result.Value =
                contract is { Arity: 0, ResultType: { } declared } && part.Value.Type != declared.DisplayName
                    ? part.Value.WithDeclaredType(declared)
                    : part.Value;
        }
        else if (constructedResult is null && contract.UsesChildResultParameter(inputIndex))
        {
            // A projection can preserve the child's type without preserving its value or facts. The type is
            // unknown while the child's is, because the contract only has the wrapper's own type parameter.
            var type = part.Value.StaticType;
            result.Value = new(
                contract.AddsNullToChildResult(inputIndex) ? AddNull(part.Value.Type) : part.Value.Type,
                valueType: type is not null && contract.AddsNullToChildResult(inputIndex)
                    ? type with { DisplayName = AddNull(type.DisplayName)!, AuthoredName = AddNull(type.AuthoredName) }
                    : type)
            {
                HasUnknownFacts = contract.HasUnknownResultFacts,
                HasDeclaredType = part.Value.HasDeclaredType,
                CertainType = contract.AddsNullToChildResult(inputIndex)
                    ? AddNull(part.Value.CertainType)
                    : part.Value.CertainType
            };
        }
        if (part.CanSucceed && contract.ReturnsSuccessfulChildValue)
        {
            path.AliasResultChecks(part.Value, result.Value);
        }
        if (recovers)
        {
            recovery.RecoverChild(operation, contract, part, path, state, diagnosticStart);
        }
        result.Include(part);
        result.Node = FlowOperationInfo.Create(PlanOperationKind.Call, contract.DisplayName, new([part.Node]));
        return part.Value.HasDeclaredType ? part.Value.StaticType : null;
    }

    private static string? AddNull(string? type) => type is null || type.EndsWith("?") ? type : type + "?";

    public FlowResult AnalyzeVariable(VariableOperationInfo operation, FlowValue? value, FlowState state, Region region)
    {
        if (value is not { IsChild: true })
        {
            var step = analysis.Plan.Owner.Contract.DisplayName;
            var expression = operation.Name is { Name.Length: > 0 } variable
                ? variable.Name
                : CallAnalysis_AnalyzeVariable_MissingExpression;
            return analysis.Reject(
                FoamDiagnosticBuilder
                    .Create(Errors.IndirectStepValue, operation.Location)
                    .Step(step)
                    .What(string.Format(CallAnalysis_AnalyzeVariable_What, step, expression))
                    .Found(string.Format(CallAnalysis_AnalyzeVariable_Found, expression))
                    .Guide(CallAnalysis_AnalyzeVariable_Guide));
        }

        state.VisitChild();
        resources.RecordChildSupplies(region, operation.Location);
        var next = FlowResult.Leaf(PlanOperationKind.Variable, operation.Name?.Name, analysis.ChildResult);
        next.HasOpenErrors = true;
        next.HasOpenChildErrors = true;
        next.CanSucceed = analysis is not RecursivePlanAnalysisState { ChildCannotSucceed: true };
        if (next.CanSucceed
            && !analysis.IsUnreachableContinuation
            && !analysis.IsUnreachableRecovery)
        {
            state.RequireResult(new(null, [next.Value.Identity], operation.Location, "", "", null));
        }
        return next;
    }

    private FlowResult CreateCallResult(
        StepContract contract,
        FlowTypeInfo? constructedResult,
        LocationInfo site,
        bool imported)
    {
        var result = FlowResult.Leaf(
            PlanOperationKind.Call,
            contract.DisplayName,
            new FlowValue(
                constructedResult?.DisplayName ?? contract.Value,
                valueType: constructedResult ?? contract.ResultType)
            {
                HasUnknownFacts = contract.HasUnknownResultFacts,
                HasDeclaredType = contract.Arity == 0
            });
        result.HasUnknownCalleeErrors = contract.HasUnknownCalleeErrors;
        result.HasOpenErrorContract = contract.HasOpenErrorContract;
        result.MessageErrorSource = contract.MessageErrorSource & MessageErrorSource.InvalidCallee;
        result.Errors.UnionWith(contract.Errors);
        foreach (var type in contract.ErrorTypes)
        {
            result.AddErrorType(imported ? type : type.AtExposure(analysis.ContainingStep.Shape.Visibility, site));
        }
        return result;
    }
}
