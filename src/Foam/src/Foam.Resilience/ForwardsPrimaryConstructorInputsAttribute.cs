namespace Foam.Resilience;

/// <summary>
/// Marks a factory that passes its inputs unchanged and in order to the step's primary constructor.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class ForwardsPrimaryConstructorInputsAttribute : Attribute;
