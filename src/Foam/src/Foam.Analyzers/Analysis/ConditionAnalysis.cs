using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using static Foam.Analyzers.Analysis.PlanAnalysisState;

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
        List<(FlowValue Value, EquatableArray<string> Facts)>? ensures = null;
        List<AnswerProof>? proofs = null;
        List<DiagnosticInfo>? diagnostics = null;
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
            if (input.Requires.Count == 0 && input.Ensures.Count == 0 && input.AnswerProofs.Count == 0)
            {
                continue;
            }

            needsChildType |= site.HasOpenType(input);
            var checkedValue = CheckArgument(argument, input, site, state, ref diagnostics);
            if (checkedValue is not null && input.Ensures.Count != 0)
            {
                (ensures ??= []).Add((checkedValue, input.Ensures));
            }
            if (checkedValue is not null && input.AnswerProofs.Count != 0)
            {
                (proofs ??= []).AddRange(
                    input.AnswerProofs.Select(proof => new AnswerProof(checkedValue, proof.Fact, proof.When, call)));
            }
        }
        return new(childArgument, ensures, proofs, diagnostics, needsChildType && childArgument is not null);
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
            .What($"'{step}' cannot compose '{call}'.")
            .Found($"The step '{contract.DisplayName}' hides 'Flow.{hidden}' and cannot take these arguments.")
            .Guide(
                $"Write 'Flow.{hidden}(...)' for Foam's operation, or pass arguments that '{contract.DisplayName}' accepts.")
            .Build();
    }

    private static FoamDiagnosticBuilder UnmatchedArgument(
        CallOperationInfo operation,
        StepContract contract,
        string call,
        CallArgumentInfo argument)
    {
        var argumentValue = string.IsNullOrWhiteSpace(argument.Source) ? "missing expression" : argument.Source;
        var suppliedArgument = argument.Parameter is { } parameter ? $"{parameter}: {argumentValue}" : argumentValue;
        var inputs =
            contract.Inputs.Count == 0
                ? "no inputs"
                : string.Join(", ", contract.Inputs.Select(static item => item.Name));
        return FoamDiagnosticBuilder
            .Create(Errors.UnmatchedArgument, argument.Location)
            .Step(contract.DisplayName)
            .What($"'{call}' cannot bind argument '{suppliedArgument}'.")
            .Found($"'{contract.DisplayName}' accepts '{inputs}'.")
            .Guide(
                operation.HiddenOperation is { } hidden
                    ? $"Match that argument to the declared input list, or write 'Flow.{hidden}(...)' for Foam's operation."
                    : "Match that argument to the declared input list.");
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

    private FlowValue? CheckArgument(
        CallArgumentInfo argument,
        StepInputInfo input,
        CallSite site,
        FlowState state,
        ref List<DiagnosticInfo>? diagnostics)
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
                UnnamedArgument(contract, call, argument.Location, input, argument.Source ?? "unnamed value"));
        }
        foreach (var required in input.Requires)
        {
            if (variable?.HasUnknownFacts != true && !state.Has(checkedValue, required))
            {
                var value = argument.Source ?? (name == "$input" ? "the preceding result" : name ?? "unnamed value");
                var (start, _) = state.FindUncheckedPath(variable, required);
                var what = $"'{call}' requires '{DisplayType(required)}' on input '{input.Name}' with value '{value}'.";
                var found = start is { } path
                    ? $"The path '{analysis.DescribePath(path)}' reaches the call without that fact."
                    : null;
                var builder = MissingInputCondition(contract, input, required, (call, value), argument.Location);
                if (start is { } related)
                {
                    builder.At(related.ToLocation()).Found(found!);
                }
                var answerAdvice = AdviseAnswerTest(variable, required);
                var issue = builder.Guide(answerAdvice ?? $"Check '{value}' before '{call}' on that path.").Build();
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
                    };
                }
                (diagnostics ??= []).Add(issue);
            }
        }
        return checkedValue;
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
                    var defaultValue = input.Default ?? "the default value";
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
                            input.Default is { } value ? $"default: {value}" : "omitted argument"));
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
        var found = $"The call omits '{input.Name}' and uses '{value}'.";
        var issue = MissingInputCondition(contract, input, fact, (call, value), operation.Location)
            .Found(found)
            .Guide(
                $"Bind '{value}' to a name and check that value before '{call}'. Pass the checked name as '{input.Name}'.")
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
                        $"'{call}' requires '{DisplayType(fact)}' on input '{input.Name}' with value '{value}'.",
                        found),
                    new(Value: null, target, default, Continuation: null, Local: ""),
                    RequiredInput(operation, contract, input.Name, target, call))
                {
                    IsOmitted = true
                }
            };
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
                var value = input ?? "the result";
                var condition = DisplayType(fact);
                var diagnostic = FoamDiagnosticBuilder
                    .Create(Errors.UnprovenPostcondition, location.ToLocation())
                    .What($"'{contract.Name}' does not establish '{condition}' on '{value}'.")
                    .Guide(
                        AdviseAnswerTest(checkedValue, fact)
                            ?? $"Establish '{condition}' on '{value}' before returning success on that path.")
                    .Avoid("Do not add another Ensures annotation to stand in for a check.")
                    .Step(contract.DisplayName)
                    .Fact(fact);
                if (result.CanSucceed
                    && (state.FindUncheckedPath(checkedValue, fact).End ?? result.SuccessEnd) is { } end)
                {
                    diagnostic
                        .Found($"The successful path '{analysis.DescribePath(end)}' lacks that fact.")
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
                return
                    $"'{proof.Call}' proves '{DisplayType(fact)}' only when its answer is '{answer}'. "
                    + $"Test the answer in a conditional, alone or as an operand of '{combination}'.";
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
                $"'{authored.Call}' requires '{DisplayType(fact)}' on input '{input.Name}' with value '{authored.Value}'.")
            .Avoid("Do not assign to the checked name in Execute. A written name carries no facts.")
            .Step(contract.DisplayName)
            .Input(input.Name)
            .Fact(fact);

    private static DiagnosticInfo UnnamedArgument(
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
        return FoamDiagnosticBuilder
            .Create(Errors.UnnamedPostconditionArgument, location)
            .Step(contract.DisplayName)
            .Input(input.Name)
            .Fact(facts.Length == 1 ? facts[0] : "")
            .What(
                $"'{call}' establishes '{string.Join(", ", facts.Select(Short))}' on input '{input.Name}', but there is no named value.")
            .Found($"Found '{expression}' for '{input.Name}'.")
            .Guide($"Bind the value before the call. Pass the same name to '{contract.DisplayName}'.")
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
            || (input is { IsChild: false, StaticType: { IsTypeParameter: true } type }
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
        List<(FlowValue Value, EquatableArray<string> Facts)>? Ensures,
        List<AnswerProof>? AnswerProofs,
        List<DiagnosticInfo>? Diagnostics,
        bool NeedsChildType);

    public readonly record struct PostconditionResult(
        StepInputInfo[] Inputs,
        EquatableArray<string> Returns,
        List<DiagnosticInfo>? Diagnostics);
}
