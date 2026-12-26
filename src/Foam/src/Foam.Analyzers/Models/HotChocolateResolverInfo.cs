using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

/// <summary>
/// A Hot Chocolate resolver that returns a step.
/// </summary>
/// <param name="Kind">How the method became a resolver.</param>
/// <param name="Namespace">The namespace of <paramref name="Class"/>, empty for the global one.</param>
/// <param name="Class">The class in which Hot Chocolate declares the partial method that completes the field.</param>
/// <param name="ConfigureMethod">The name of that partial method.</param>
/// <param name="Step">The returned step.</param>
/// <param name="StepType">The type name of the step in generated code.</param>
/// <param name="Value">
/// The value type of the step, or null while it is only known to the contract of a step in the same project.
/// </param>
/// <param name="Errors">The declared errors of the step, empty while <paramref name="Value"/> is null.</param>
/// <param name="HasPostProcessor">
/// Whether an attribute of the method, such as <c>[UsePaging]</c>, decides how a list is read from the result.
/// </param>
/// <param name="HasMutationConventions">Whether generated code can use the mutation conventions.</param>
/// <param name="IsNodeResolver">
/// Whether the fields <c>node</c> and <c>nodes</c> call the resolver. In an object type it is no field of its own.
/// </param>
/// <param name="NeedsNullability">
/// Whether generated code has to state the nullability of <paramref name="Value"/>. The compiler leaves it out of the
/// metadata of that code, and Hot Chocolate would know it from an ordinary resolver.
/// </param>
internal sealed record HotChocolateResolverInfo(
    HotChocolateResolverKind Kind,
    string Namespace,
    string Class,
    string ConfigureMethod,
    StepIdentityInfo Step,
    string StepType,
    string? Value,
    EquatableArray<ErrorTypeInfo> Errors,
    bool HasPostProcessor,
    bool HasMutationConventions,
    bool IsNodeResolver,
    bool NeedsNullability);
