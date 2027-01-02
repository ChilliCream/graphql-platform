using System.Collections.Immutable;
using System.ComponentModel;

namespace Foam;

/// <summary>
/// Collects the services that the application's steps need and checks their registrations without resolving them.
/// Generated code calls it from the list it passes to <c>ValidateOnStart</c>.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ServiceCheck
{
    private readonly ServiceValidationVisitor _visitor;

    internal ServiceCheck(ServiceValidationVisitor visitor)
    {
        _visitor = visitor;
    }

    /// <summary>
    /// Checks the services that one step needs.
    /// </summary>
    /// <param name="stepType">The step that needs the services.</param>
    /// <param name="services">The service types that must be registered.</param>
    /// <param name="location">The source location to report for the step, if known.</param>
    /// <exception cref="ArgumentNullException"><paramref name="stepType"/> is null.</exception>
    public void Add(Type stepType, ImmutableArray<Type> services, SourceLocation? location)
    {
        ArgumentNullException.ThrowIfNull(stepType);

        if (!services.IsDefaultOrEmpty)
        {
            _visitor.CheckServices(stepType, services, location);
        }
    }

    /// <summary>
    /// Checks the services declared by a plan and its linked callees.
    /// Calls whose service requirements Foam cannot inspect are not reported.
    /// </summary>
    /// <param name="plan">The root node of the plan.</param>
    /// <exception cref="ArgumentNullException"><paramref name="plan"/> is null.</exception>
    public void Add(PlanNode plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        _visitor.CheckPlan(plan);
    }
}
