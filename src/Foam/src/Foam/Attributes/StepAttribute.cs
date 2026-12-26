namespace Foam;

/// <summary>
/// Declares a reusable computation. Its primary constructor captures the inputs.
/// </summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, Inherited = false)]
public sealed class StepAttribute : Attribute;
