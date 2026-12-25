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
    public StepIdentityInfo Identity => new(Namespace, Name, Arity);

    public bool IsInvalid { get; init; }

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

    public EquatableArray<string> Requires { get; init; }

    // A non-generic wrapper can be named directly by a step-level Pre<T>.
    public string? ScopeType { get; init; }

    public EquatableArray<string> Resources { get; init; }

    public EquatableArray<string> Supplies { get; init; }

    public bool PreservesChildValue { get; init; }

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
    /// with the errors of its child, but its callers know them, so its contract does not declare open errors.
    /// </summary>
    public bool HasFailureCase => HasOpenErrorContract || (HasChild && ResultType is not { IsTypeParameter: true });

    public bool HasUncertainChildInputOrder { get; init; }

    public bool UsesChildResultParameter(int inputIndex)
        => Arity > 0
        && Return == ExecutionReturn.Composition
        && (uint)inputIndex < (uint)Inputs.Count
        && ResultType is { IsTypeParameter: true } result
        && Inputs[inputIndex].ChildResultType is { IsTypeParameter: true } child
        && result.Name == child.Name
        && Value == Inputs[inputIndex].ChildValue;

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
