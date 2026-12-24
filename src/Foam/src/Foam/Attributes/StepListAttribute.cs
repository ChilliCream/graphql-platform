using System.ComponentModel;

namespace Foam;

/// <summary>
/// Names the generated class that lists the steps of an assembly for the startup check.
/// </summary>
/// <param name="type">The class that lists the steps.</param>
[AttributeUsage(AttributeTargets.Assembly)]
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class StepListAttribute(Type type) : Attribute
{
    /// <summary>
    /// Gets the class that lists the steps.
    /// </summary>
    public Type Type { get; } = type;
}
