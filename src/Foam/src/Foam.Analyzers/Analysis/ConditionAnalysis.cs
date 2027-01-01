using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using static Foam.Analyzers.Analysis.PlanAnalysisState;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Checks conditions on call arguments and on the composition's inputs and result.
/// </summary>
internal sealed class ConditionAnalysis(PlanAnalysisState analysis)
{
    public const string HiddenOperationRejection = "hidden operation";
    public const string HiddenStepRejection = "hidden step";

    /// <summary>
    /// Checks the conditions on the arguments. <paramref name="childType"/> is the type of the child's value once the
    /// child is analyzed.
    /// </summary>
    public ArgumentResult CheckArguments(
        CallOperationInfo operation,
        StepContract contract,
        FlowState state,
        FlowTypeInfo? childType = null)
    {
        var call = operation.Source ?? operation.Name ?? contract.Name;
        var constructed = FindConstructedTypes(operation, contract);
        var site = new CallSite(operation, contract, call, constructed, childType, analysis.Plan.Owner.Contract);
        var needsChildType = false;
        (CallArgumentInfo Argument, int InputIndex)? childArgument = null;
        List<(FlowValue Value, EquatableArray<string> Facts, bool ResultOnly)>? ensures = null;
        List<AnswerProof>? proofs = null;
        List<DiagnosticInfo>? diagnostics = null;
        List<object>? reportedResults = null;
        for (var i = 0; i < operation.Arguments.Count; i++)
        {
            var argument = operation.Arguments[i];
            var input = contract.FindInput(argument, i, out var inputIndex);
            if (input is null)
            {
                (diagnostics ??= []).Add(UnmatchedArgument(operation, contract, call, argument).Build());
                continue;
            }

            if (input.IsChild)
            {
                childArgument = (argument, contract.HasUncertainChildInputOrder ? -1 : inputIndex);
            }
            if (input.Requires.Count == 0
                && input.Ensures.Count == 0
                && input.AnswerProofs.Count == 0)
            {
                continue;
            }

            needsChildType |= site.HasOpenType(input);
            var (checkedValue, resultOnly) = CheckArgument(
                argument,
                input,
                site,
                state,
                ref diagnostics,
                ref reportedResults);
            if (checkedValue is not null && input.Ensures.Count != 0)
            {
                (ensures ??= []).Add((checkedValue, input.Ensures, resultOnly));
            }
            if (checkedValue is not null && input.AnswerProofs.Count != 0)
            {
                (proofs ??= []).AddRange(
                    input.AnswerProofs.Select(proof => new AnswerProof(checkedValue, proof.Fact, proof.When, call)
                    {
                        ResultOnly = resultOnly
                    }));
            }
        }
        return new(
            childArgument,
            ensures,
            proofs,
            diagnostics,
            reportedResults,
            needsChildType && childArgument is not null);
    }

    /// <summary>
    /// The step that hides an operation has no conversion for a variable that holds the result of another step.
    /// </summary>
    public static bool CannotTakeVariable(CallOperationInfo operation, StepContract contract, FlowState state)
    {
        if (contract.Arity != 0)
        {
            return false;
        }

        for (var i = 0; i < operation.Arguments.Count; i++)
        {
            var argument = operation.Arguments[i];
            if (argument.Value is null
                && state.Lookup(argument.Variable) is { HasDeclaredType: true, StaticType: { } type }
                && contract.FindInput(argument, i)?.StaticType is { } input
                && type.CannotPassTo(input))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The one diagnostic for a bare call that C# binds to <c>Foam.Flow</c> because the step of that name cannot
    /// take its arguments.
    /// </summary>
    public DiagnosticInfo ReportRejectedByHidingStep(CallOperationInfo operation, StepContract contract, string hidden)
    {
        var call = operation.Source ?? operation.Name ?? contract.Name;
        var step = analysis.Plan.Owner.Contract.DisplayName;
        for (var i = 0; i < operation.Arguments.Count; i++)
        {
            if (contract.FindInput(operation.Arguments[i], i, out _) is null)
            {
                return UnmatchedArgument(operation, contract, call, operation.Arguments[i])
                    .PlanRejection(HiddenOperationRejection, step)
                    .Build();
            }
        }

        return FoamDiagnosticBuilder
            .Create(Errors.UnrecognizedPlanConstruct, operation.Location)
            .Step(step)
            .What(string.Format(ConditionAnalysis_ReportRejectedByHidingStep_What, step, call))
            .Found(string.Format(ConditionAnalysis_ReportRejectedByHidingStep_Found, contract.DisplayName, hidden))
            .Guide(string.Format(ConditionAnalysis_ReportRejectedByHidingStep_Guide, hidden, contract.DisplayName))
            .Build();
    }

    private static FoamDiagnosticBuilder UnmatchedArgument(
        CallOperationInfo operation,
        StepContract contract,
        string call,
        CallArgumentInfo argument)
    {
        var argumentValue = string.IsNullOrWhiteSpace(argument.Source)
            ? ConditionAnalysis_UnmatchedArgument_MissingExpression
            : argument.Source;
        var suppliedArgument = argument.Parameter is { } parameter ? $"{parameter}: {argumentValue}" : argumentValue;
        var inputs =
            contract.Inputs.Count == 0
                ? ConditionAnalysis_UnmatchedArgument_NoInputs
                : string.Join(", ", contract.Inputs.Select(static item => item.Name));
        return FoamDiagnosticBuilder
            .Create(Errors.UnmatchedArgument, argument.Location)
            .Step(contract.DisplayName)
            .What(string.Format(ConditionAnalysis_UnmatchedArgument_What, call, suppliedArgument))
            .Found(string.Format(ConditionAnalysis_UnmatchedArgument_Found, contract.DisplayName, inputs))
            .Guide(
                operation.HiddenOperation is { } hidden
                    ? string.Format(ConditionAnalysis_UnmatchedArgument_Guide, hidden)
                    : ConditionAnalysis_UnmatchedArgument_GuideUnmatchedInput);
    }

    internal static ConstructedCallInfo? FindConstructedTypes(CallOperationInfo operation, StepContract contract)
    {
        var constructed = operation.Extension?.ConstructedTypes;
        foreach (var candidate in operation.ConstructedTypes)
        {
            if (candidate.Target == contract.Identity)
            {
                return candidate;
            }
        }
        return constructed;
    }

    /// <summary>
    /// The type argument that C# infers for a type parameter from the values of earlier steps. Every input for it must
    /// take a value of the same declared type, because C# can convert one of them otherwise. The child decides the type
    /// parameter of its own value.
    /// </summary>
    internal static FlowTypeInfo? FindArgumentType(
        CallOperationInfo operation,
        StepContract contract,
        FlowTypeInfo? parameter,
        FlowState state)
    {
        if (parameter is not { IsTypeParameter: true }
            || operation is not { FactoryName: not null, FactoryArity: null, Constructor: null }
            || contract.Inputs.Any(input =>
                input.IsChild
                    ? input.ChildResultType?.Contains(parameter) != false
                    : input is { StaticType: null, HasUncertainChildType: false }
            ))
        {
            return null;
        }

        FlowTypeInfo? type = null;
        for (var i = 0; i < operation.Arguments.Count; i++)
        {
            var argument = operation.Arguments[i];
            if (contract.FindInput(argument, i) is not { IsChild: false, StaticType: { } input }
                || !input.Contains(parameter))
            {
                continue;
            }
            if (!input.IsSameType(parameter)
                || PlanAnalysis.ReadValue(argument.Value, argument.Variable, state)
                    is not { HasDeclaredType: true, StaticType: { ContainsDynamic: false } value }
                || type?.IsSameType(value) == false)
            {
                return null;
            }
            type = value;
        }
        return type;
    }

    private (FlowValue? Value, bool ResultOnly) CheckArgument(
        CallArgumentInfo argument,
        StepInputInfo input,
        CallSite site,
        FlowState state,
        ref List<DiagnosticInfo>? diagnostics,
        ref List<object>? reportedResults)
    {
        var (operation, contract, call, constructed, childType, _) = site;
        var name = (argument.Value?.Binding ?? argument.Variable)?.Name;
        var variable = PlanAnalysis.ReadValue(argument.Value, argument.Variable, state);
        var target =
            constructed?.FindInput(input.Name)
            ?? (
                site.HasOpenType(input)
                    ? childType
                    : FindArgumentType(operation, contract, input.StaticType, state) ?? input.StaticType);
        var checkedValue =
            variable is not null && target is not null && variable.StaticType?.CanPassTo(target) == true
                ? variable
                : null;
        if (name is null
            && input.Requires.Count == 0
            && (input.Ensures.Count != 0 || input.AnswerProofs.Count != 0))
        {
            (diagnostics ??= []).Add(
                UnnamedArgument(
                    contract,
                    call,
                    argument.Location,
                    input,
                    argument.Source ?? ConditionAnalysis_UnnamedValue));
        }
        foreach (var required in input.Requires)
        {
            if (variable?.HasUnknownFacts != true && !state.Has(checkedValue, required))
            {
                var value =
                    argument.Source
                    ?? (
                        name == "$input"
                            ? ConditionAnalysis_CheckArgument_PrecedingResult
                            : name ?? ConditionAnalysis_UnnamedValue);
                var (start, _) = state.FindUncheckedPath(variable, required);
                start = analysis.PrivateCall ?? start;
                var what = string.Format(
                    ConditionAnalysis_MissingInputCondition_What,
                    call,
                    DisplayType(required),
                    input.Name,
                    value);
                var found = start is { } path
                    ? string.Format(ConditionAnalysis_CheckArgument_FoundPath, analysis.DescribePath(path))
                    : null;
                var builder = MissingInputCondition(contract, input, required, (call, value), argument.Location);
                if (start is { } related)
                {
                    builder.At(related.ToLocation()).Found(found!);
                }
                var answerAdvice = AdviseAnswerTest(variable, required);
                var issue = builder
                    .Guide(answerAdvice ?? string.Format(ConditionAnalysis_CheckArgument_Guide, value, call))
                    .Build();
                if (answerAdvice is null
                    && (checkedValue?.StaticType ?? target ?? variable?.StaticType) is { } actualType)
                {
                    var (continuation, local) = analysis.CheckContinuation(operation, argument);
                    issue = issue with
                    {
                        Repair = new ContractRepair.Condition(
                            analysis.Plan.Owner.Contract.Namespace,
                            required,
                            new(what, found),
                            new(
                                name is null or "$input" ? null : value,
                                actualType,
                                analysis.ReadStyle(operation.Location),
                                continuation,
                                local)
                            {
                                ConvertValue =
                                    variable?.StaticType is { } sourceType && !sourceType.CanPassTo(actualType)
                            },
                            RequiredInput(operation, contract, input.Name, target ?? actualType, call))
                        {
                            PrivateGroup = FindPrivateGroup(contract, required)
                        }
                    };
                }
                (diagnostics ??= []).Add(issue);
                if (variable is not null
                    && !analysis.IsUnreachableContinuation
                    && !analysis.IsUnreachableRecovery)
                {
                    foreach (var check in state.ResultChecks)
                    {
                        if (check.Fact == required && check.Names(variable))
                        {
                            (reportedResults ??= []).Add(check.Identity);
                        }
                    }
                }
            }
        }
        var resultOnly =
            checkedValue is null
            && target is not null
            && (
                variable?.ResultCheckType?.CanPassTo(target) == true
                || variable is { StaticType: null, ResultElement: not null }
                    && ForEachTypes.KeepsCollectedItems(variable.CertainType, target));
        return (resultOnly ? variable : checkedValue, resultOnly);
    }

    public List<DiagnosticInfo>? CheckOmittedInputs(CallOperationInfo operation, StepContract contract)
    {
        List<DiagnosticInfo>? diagnostics = null;
        var call = operation.Source ?? operation.Name ?? contract.Name;
        // Optional arguments have no binding at the call site. Their default
        // values cannot satisfy a condition on a specific input.
        if (operation.Arguments.Count < contract.Inputs.Count)
        {
            foreach (var input in contract.Inputs)
            {
                if (input.IsChild
                    || input.Requires.Count == 0 && input.Ensures.Count == 0 && input.AnswerProofs.Count == 0)
                {
                    continue;
                }
                var supplied = false;
                for (var i = 0; i < operation.Arguments.Count; i++)
                {
                    if (contract.FindInput(operation.Arguments[i], i) == input)
                    {
                        supplied = true;
                        break;
                    }
                }
                if (!supplied && input.Requires.Count != 0)
                {
                    var defaultValue = input.Default ?? ConditionAnalysis_CheckOmittedInputs_DefaultValue;
                    (diagnostics ??= []).Add(MissingOmittedCondition(operation, contract, input, call, defaultValue));
                }
                else if (!supplied)
                {
                    (diagnostics ??= []).Add(
                        UnnamedArgument(
                            contract,
                            call,
                            operation.Location,
                            input,
                            input.Default is { } value
                                ? string.Format(ConditionAnalysis_CheckOmittedInputs_DefaultArgument, value)
                                : ConditionAnalysis_CheckOmittedInputs_OmittedArgument));
                }
            }
        }
        return diagnostics;
    }

    private DiagnosticInfo MissingOmittedCondition(
        CallOperationInfo operation,
        StepContract contract,
        StepInputInfo input,
        string call,
        string value)
    {
        var fact = input.Requires[0];
        var found = string.Format(ConditionAnalysis_MissingOmittedCondition_Found, input.Name, value);
        var issue = MissingInputCondition(contract, input, fact, (call, value), operation.Location)
            .Found(found)
            .Guide(string.Format(ConditionAnalysis_MissingOmittedCondition_Guide, value, call, input.Name))
            .Build();
        var target = FindConstructedTypes(operation, contract)?.FindInput(input.Name) ?? input.StaticType;
        return target is null
            ? issue
            : issue with
            {
                Repair = new ContractRepair.Condition(
                    analysis.Plan.Owner.Contract.Namespace,
                    fact,
                    new(
                        string.Format(
                            ConditionAnalysis_MissingInputCondition_What,
                            call,
                            DisplayType(fact),
                            input.Name,
                            value),
                        found),
                    new(Value: null, target, default, Continuation: null, Local: ""),
                    RequiredInput(operation, contract, input.Name, target, call))
                {
                    IsOmitted = true,
                    PrivateGroup = FindPrivateGroup(contract, fact)
                }
            };
    }

    private string? FindPrivateGroup(StepContract contract, string fact)
    {
        var owner = "global::" + analysis.Plan.Owner.Contract.DisplayName;
        foreach (var (condition, scope) in contract.PrivateConditions)
        {
            if (condition == fact
                && (contract.IsReferenced || !owner.StartsWith(scope + ".", StringComparison.Ordinal)))
            {
                return scope.Substring("global::".Length);
            }
        }
        return null;
    }

    private ContractRepair.Requirement RequiredInput(
        CallOperationInfo operation,
        StepContract contract,
        string input,
        FlowTypeInfo type,
        string call)
        => new(analysis.Plan.GetBinding(operation).Imported ? null : contract.Identity, input, type, call);

    public PostconditionResult CheckPostconditions(
        StepContract contract,
        FlowValue[] inputs,
        FlowState state,
        FlowResult result)
    {
        var site = new PostconditionSite(analysis.Plan.Owner.Body!.Location, state, result);
        List<DiagnosticInfo>? diagnostics = null;
        var effectiveInputs = new StepInputInfo[inputs.Length];
        for (var i = 0; i < inputs.Length; i++)
        {
            var input = contract.Inputs[i];
            var facts = state.Facts(inputs[i]);
            Verify(contract, site, new(input.Ensures, facts, input.Name, inputs[i]), ref diagnostics);
            effectiveInputs[i] = input with { Ensures = facts };
        }
        var returns = state.Facts(result.Value);
        if (!result.Value.HasUnknownFacts)
        {
            Verify(contract, site, new(contract.Ensures, returns, Input: null, result.Value), ref diagnostics);
        }
        return new(effectiveInputs, returns, diagnostics);
    }

    private void Verify(
        StepContract contract,
        PostconditionSite site,
        PostconditionFacts facts,
        ref List<DiagnosticInfo>? diagnostics)
    {
        var (declared, actual, input, checkedValue) = facts;
        var (location, state, result) = site;
        foreach (var fact in declared)
        {
            if (!actual.Contains(fact))
            {
                var value = input ?? ConditionAnalysis_Verify_Result;
                var condition = DisplayType(fact);
                var diagnostic = FoamDiagnosticBuilder
                    .Create(Errors.UnprovenPostcondition, location.ToLocation())
                    .What(string.Format(ConditionAnalysis_Verify_What, contract.Name, condition, value))
                    .Guide(
                        AdviseAnswerTest(checkedValue, fact)
                            ?? string.Format(ConditionAnalysis_Verify_Guide, condition, value))
                    .Avoid(ConditionAnalysis_Verify_Avoid)
                    .Step(contract.DisplayName)
                    .Fact(fact);
                if (result.CanSucceed
                    && (state.FindUncheckedPath(checkedValue, fact).End ?? result.SuccessEnd) is { } end)
                {
                    diagnostic
                        .Found(string.Format(ConditionAnalysis_Verify_Found, analysis.DescribePath(end)))
                        .At(end.ToLocation());
                }
                if (input is not null)
                {
                    diagnostic.Input(input);
                }
                (diagnostics ??= []).Add(diagnostic.Build());
            }
        }
    }

    private string? AdviseAnswerTest(FlowValue? value, string fact)
    {
        foreach (var proof in analysis.AnswerProofs)
        {
            if (proof.Subject.Identity == value?.Identity && proof.Fact == fact)
            {
                var (answer, combination) = proof.When ? ("true", "&&") : ("false", "||");
                return string.Format(
                    ConditionAnalysis_AdviseAnswerTest_Guide,
                    DiagnosticSource.Quote(proof.Call),
                    DisplayType(fact),
                    answer,
                    combination);
            }
        }
        return null;
    }

    private static FoamDiagnosticBuilder MissingInputCondition(
        StepContract contract,
        StepInputInfo input,
        string fact,
        (string Call, string Value) authored,
        LocationInfo location)
        => FoamDiagnosticBuilder
            .Create(Errors.MissingInputCondition, location.ToLocation())
            .What(
                string.Format(
                    ConditionAnalysis_MissingInputCondition_What,
                    authored.Call,
                    DisplayType(fact),
                    input.Name,
                    authored.Value))
            .Avoid(ConditionAnalysis_MissingInputCondition_Avoid)
            .Step(contract.DisplayName)
            .Input(input.Name)
            .Fact(fact);

    private DiagnosticInfo UnnamedArgument(
        StepContract contract,
        string call,
        LocationInfo location,
        StepInputInfo input,
        string expression)
    {
        var facts = input
            .Ensures.Concat(input.AnswerProofs.Select(static proof => proof.Fact))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var descriptor = Errors.UnnamedPostconditionArgument;
        if (!analysis.IsUnreachableContinuation
            && !analysis.IsUnreachableRecovery
            && descriptor.DefaultSeverity == DiagnosticSeverity.Error
            && descriptor.CustomTags.Contains(WellKnownDiagnosticTags.NotConfigurable))
        {
            (analysis.UnnamedResultCheckFacts ??= []).UnionWith(facts);
        }
        return FoamDiagnosticBuilder
            .Create(descriptor, location)
            .Step(contract.DisplayName)
            .Input(input.Name)
            .Fact(facts.Length == 1 ? facts[0] : "")
            .What(
                string.Format(
                    ConditionAnalysis_UnnamedArgument_What,
                    call,
                    string.Join(", ", facts.Select(Short)),
                    input.Name))
            .Found(string.Format(ConditionAnalysis_UnnamedArgument_Found, expression, input.Name))
            .Guide(string.Format(ConditionAnalysis_UnnamedArgument_Guide, contract.DisplayName))
            .Build();
    }

    private readonly record struct CallSite(
        CallOperationInfo Operation,
        StepContract Contract,
        string Call,
        ConstructedCallInfo? Constructed,
        FlowTypeInfo? ChildType,
        StepContract Owner)
    {
        /// <summary>
        /// The input has the type of the child's value, and the call alone does not tell it. A type parameter of the
        /// owner is a type that the call does tell.
        /// </summary>
        public bool HasOpenType(StepInputInfo input)
            => input.HasUncertainChildType
            || (
                input is { IsChild: false, StaticType: { IsTypeParameter: true } type }
                && Constructed?.FindInput(input.Name) is null
                && !Owner.Inputs.Any(own => (own.ChildResultType ?? own.StaticType)?.Contains(type) == true)
                && Contract.Inputs.Any(other => other.ChildResultType?.IsSameType(type) == true));
    }

    private readonly record struct PostconditionSite(LocationInfo Location, FlowState State, FlowResult Result);

    private readonly record struct PostconditionFacts(
        EquatableArray<string> Declared,
        EquatableArray<string> Actual,
        string? Input,
        FlowValue Value);

    public readonly record struct ArgumentResult(
        (CallArgumentInfo Argument, int InputIndex)? ChildArgument,
        List<(FlowValue Value, EquatableArray<string> Facts, bool ResultOnly)>? Ensures,
        List<AnswerProof>? AnswerProofs,
        List<DiagnosticInfo>? Diagnostics,
        List<object>? ReportedResults,
        bool NeedsChildType);

    public readonly record struct PostconditionResult(
        StepInputInfo[] Inputs,
        EquatableArray<string> Returns,
        List<DiagnosticInfo>? Diagnostics);
}
