using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Foam;

/// <summary>
/// Provides human-readable descriptions of Foam plans.
/// </summary>
public static class PlanExtensions
{
    private const DynamicallyAccessedMemberTypes InputMembers =
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties;

    /// <summary>
    /// Describes the operation without running a step or resolving a service.
    /// The text is for people, and its format can change in any version.
    /// </summary>
    /// <remarks>
    /// The header describes the authored step; after a rewrite, read the body for the rewritten plan.
    /// Reading a called step's plan can run that step's static constructor.
    /// A handwritten <c>int</c> switch with cases numbered consecutively from zero in order and a computed
    /// success default with no declared reads is printed without its default branch.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="plan"/> is null.</exception>
    public static string Explain<[DynamicallyAccessedMembers(InputMembers)] TRoot, TResult>(
        this Plan<TRoot, TResult> plan)
        where TRoot : IStep<TResult>
    {
        ArgumentNullException.ThrowIfNull(plan);

        var step = typeof(TRoot);
        return new PlanExplainVisitor().Explain(plan.Root, step, FindInputs(step));
    }

    private static ParameterInfo[] FindInputs([DynamicallyAccessedMembers(InputMembers)] Type step)
    {
        var properties = step.GetProperties(BindingFlags.Instance | BindingFlags.Public);
        ParameterInfo[] inputs = [];
        foreach (var constructor in step.GetConstructors())
        {
            var parameters = constructor.GetParameters();
            if (parameters.Length > inputs.Length
                && parameters.All(parameter =>
                    properties.Any(property =>
                        property.Name == parameter.Name && property.PropertyType == parameter.ParameterType
                    )
                ))
            {
                inputs = parameters;
            }
        }

        return inputs;
    }
}
