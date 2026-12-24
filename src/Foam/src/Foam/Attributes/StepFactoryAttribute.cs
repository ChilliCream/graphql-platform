using System.ComponentModel;

namespace Foam;

/// <summary>
/// Marks a method as a factory for a Foam step.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class StepFactoryAttribute : Attribute;
