using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

/// <summary>
/// Facts available at a call site without inspecting the implementation.
/// </summary>
internal record StepContract(
    string Namespace,
    string Name,
    int Arity,
    string Value,
    EquatableArray<StepInputInfo> Inputs)
{
    public StepIdentityInfo Identity
        => new(Namespace, Name, Arity, IsGrouped) { PrivateOwnerArity = PrivateOwnerArity };

    public int? PrivateOwnerArity { get; init; }

    public bool IsGrouped { get; init; }

    public bool IsInvalid { get; init; }

    public string? ConditionNameCollision { get; init; }

    public string? AmbiguousSupply { get; init; }

    // An invalid plan can still have an authored declaration and a publishable error contract.
    internal bool HasRejectedPlan { get; init; }

    internal bool IsPlanUnavailable => IsInvalid || HasRejectedPlan;

    // A rejected cycle or leaf outcome makes the declared error set unreliable for diagnostics only.
    internal bool HasUnreliableErrors { get; init; }

    public bool HasUnknownCalleeErrors { get; init; }

    public bool HasOpenErrorContract { get; init; }

    public MessageErrorSource MessageErrorSource { get; init; }

    public bool CanProjectMessageResponse
        => !HasOpenErrorContract && !HasUnknownCalleeErrors && MessageErrorSource == MessageErrorSource.None;

    public bool HasUnknownResultFacts { get; init; }

    public bool IsSynchronous { get; init; }

    /// <summary>
    /// Gets the authored return shape for a declaration in the current compilation.
    /// </summary>
    public ExecutionReturn Return { get; init; }

    public string DisplayName => Identity.DisplayName;

    public string? ExternAlias { get; init; }

    /// <summary>
    /// Gets whether a referenced assembly declares the step.
    /// </summary>
    public bool IsReferenced { get; init; }

    public string? ImportedMetadataName { get; init; }

    public string? ImportedTypeName { get; init; }

    public bool HasUnresolvedFactoryType { get; init; }

    public bool OmitTypeArgumentsExample { get; init; }

    public EquatableArray<string> Services { get; init; }

    public EquatableArray<string> OptionalResources { get; init; }

    public bool HasUnknownServices { get; init; }

    public EquatableArray<string> Errors { get; init; }

    public EquatableArray<ErrorTypeInfo> ErrorTypes { get; init; }

    public EquatableArray<string> Ensures { get; init; }

    public EquatableArray<string> RequiresResult { get; init; }

    // A recovery may return a fallback, but a successful child still supplies the wrapper's result.
    public bool ReturnsSuccessfulChildValue { get; init; }

    /// <summary>
    /// Conditions that can be named only inside the specified declaring types.
    /// </summary>
    public EquatableArray<(string Fact, string Scope)> PrivateConditions { get; init; }

    /// <summary>
    /// Private conditions supplied by the caller as type arguments to a referenced step.
    /// </summary>
    public EquatableArray<(string Fact, string Scope)> CallerPrivateConditions { get; init; }

    /// <summary>
    /// Gets the type parameters whose type arguments are facts on the returned value.
    /// </summary>
    public EquatableArray<string> OpenEnsures { get; init; }

    /// <summary>
    /// Gets whether a condition is unknown until the type arguments of a call are known.
    /// </summary>
    public bool HasOpenConditions
    {
        get
        {
            if (OpenEnsures.Count != 0)
            {
                return true;
            }
            foreach (var input in Inputs)
            {
                if (input.HasOpenConditions)
                {
                    return true;
                }
            }
            return false;
        }
    }

    public EquatableArray<string> Requires { get; init; }

    /// <summary>
    /// Gets whether a caller must establish a condition on an input, around the step, or on its result.
    /// </summary>
    public bool HasRequirements
        => Requires.Count != 0
        || RequiresResult.Count != 0
        || Inputs.Any(static input => input.Requires.Count != 0 || input.OpenRequires.Count != 0);

    // A non-generic wrapper can be named directly by a step-level Requires<T>.
    public string? ScopeType { get; init; }

    public EquatableArray<string> Resources { get; init; }

    public EquatableArray<string> Supplies { get; init; }

    public bool PreservesChildValue { get; init; }

    /// <summary>
    /// Gets the types of child errors that never leave this wrapper. The type <c>object</c> stands for all of them.
    /// </summary>
    public EquatableArray<ErrorTypeInfo> HandledChildErrors { get; init; }

    /// <summary>
    /// Gets whether no error of the child leaves this wrapper, also not one that its callers cannot list.
    /// </summary>
    public bool HandlesAllChildErrors => HandledChildErrors.Any(static error => error.IsObject);

    /// <summary>
    /// Gets whether the wrapper can succeed after its child failed. The handled types do not tell: a wrapper that
    /// handles an error on one of two paths still passes it on.
    /// </summary>
    public bool RecoversChild { get; init; }

    public bool HasImplicitConversion { get; init; }

    public bool HasAuthoredStepInterface { get; init; }

    public FlowTypeInfo? ResultType { get; init; }

    public bool HasChild
    {
        get
        {
            foreach (var input in Inputs)
            {
                if (input.IsChild)
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// Gets whether the typed result has a case for a failure that the declaration cannot list. A wrapper also fails
    /// with the errors of its child that it does not handle, but its callers know them, so its contract does not declare
    /// open errors.
    /// </summary>
    public bool HasFailureCase
        => HasOpenErrorContract || (HasChild && !HandlesAllChildErrors && ResultType is not { IsTypeParameter: true });

    public bool HasUncertainChildInputOrder { get; init; }

    /// <summary>
    /// The type parameter is the type of the child's value, so the child decides its type argument.
    /// </summary>
    public bool HasChildType(string typeParameter)
        => Inputs.Any(input =>
            input is { ChildResultType.IsTypeParameter: true } && input.ChildValue == typeParameter
        );

    public bool UsesChildResultParameter(int inputIndex)
        => Arity > 0
        && Return == ExecutionReturn.Composition
        && (uint)inputIndex < (uint)Inputs.Count
        && ResultType is { IsTypeParameter: true } result
        && Inputs[inputIndex].ChildResultType is { IsTypeParameter: true } child
        && result.Name == child.Name
        && (Value == Inputs[inputIndex].ChildValue || AddsNullToChildResult(inputIndex));

    /// <summary>
    /// The wrapper returns <c>T?</c> for a child that returns <c>T</c>.
    /// </summary>
    public bool AddsNullToChildResult(int inputIndex)
        => ResultType is { IsTypeParameter: true } && Value == Inputs[inputIndex].ChildValue + "?";

    /// <summary>
    /// Leaves out the type of each input that follows from the value of the child. A check then counts only when the
    /// linked plan knows the type.
    /// </summary>
    public StepContract WithoutChildTypes()
        => Inputs.First(static input => input.IsChild).ChildResultType is not { } child
            ? this
            : this with
            {
                Inputs = new(
                    Inputs.Select(input =>
                        input.StaticType is { } type && type.Contains(child)
                            ? input with { StaticType = null, HasUncertainChildType = type.IsSameType(child) }
                            : input
                    ))
            };

    public StepInputInfo? FindInput(CallArgumentInfo argument, int index) => FindInput(argument, index, out _);

    public StepInputInfo? FindInput(CallArgumentInfo argument, int index, out int inputIndex)
    {
        inputIndex = -1;
        if (argument.Parameter is { } name)
        {
            StepInputInfo? match = null;
            for (var i = 0; i < Inputs.Count; i++)
            {
                var input = Inputs[i];
                // A factory lowercases the initial letter. Everything after it
                // remains significant, including distinctions such as Id vs ID.
                if (name.Length == input.Name.Length
                    && name.Length > 0
                    && char.ToLowerInvariant(name[0]) == char.ToLowerInvariant(input.Name[0])
                    && string.CompareOrdinal(name, 1, input.Name, 1, name.Length - 1) == 0)
                {
                    if (match is not null)
                    {
                        inputIndex = -1;
                        return match;
                    }
                    match = input;
                    inputIndex = i;
                }
            }
            return match;
        }
        if (index < Inputs.Count)
        {
            inputIndex = index;
            return Inputs[index];
        }
        return null;
    }
}
