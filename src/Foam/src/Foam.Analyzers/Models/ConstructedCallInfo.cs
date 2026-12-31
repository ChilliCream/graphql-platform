using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

/// <summary>
/// The constructed types of condition-bearing inputs for a local call target.
/// </summary>
internal sealed record ConstructedCallInfo(
    StepIdentityInfo Target,
    EquatableArray<(string Name, FlowTypeInfo Type)> Inputs)
{
    /// <summary>
    /// Gets the constructed result of a plain leaf or a composition whose result depends on type arguments.
    /// </summary>
    public FlowTypeInfo? Result { get; init; }

    /// <summary>
    /// Gets the type arguments as facts if a condition of the step names a type parameter. A fact is null if the call
    /// does not decide it.
    /// </summary>
    public EquatableArray<(
        string Name,
        string? Fact,
        bool IsErrorType,
        EquatableArray<string> PrivateScopes)> TypeArguments
    { get; init; }

    public FlowTypeInfo? FindInput(string name)
    {
        foreach (var input in Inputs)
        {
            if (input.Name == name)
            {
                return input.Type;
            }
        }
        return null;
    }
}
