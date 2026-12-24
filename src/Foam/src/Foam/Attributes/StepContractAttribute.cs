using System.ComponentModel;

namespace Foam;

/// <summary>
/// Describes a reusable step to callers compiled in other assemblies.
/// </summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, Inherited = false)]
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class StepContractAttribute(
    Type[] errors,
    Type[] ensures,
    Type[] resources,
    Type[] supplies,
    bool preservesChild) : Attribute
{
    /// <summary>
    /// Describes a step whose only declared effects are its errors.
    /// </summary>
    public StepContractAttribute(params Type[] errors) : this(errors, [], [], [], false) { }

    /// <summary>
    /// Errors introduced by the step itself.
    /// </summary>
    public Type[] Errors { get; } = errors;

    /// <summary>
    /// Entries in <see cref="Errors"/> that also cover assignable runtime error tags.
    /// </summary>
    public Type[] RuntimeTagBounds { get; set; } = [];

    /// <summary>
    /// Whether the step can return errors outside its declared contract.
    /// </summary>
    public bool HasOpenErrors { get; set; }

    /// <summary>
    /// Facts guaranteed on the returned value.
    /// </summary>
    public Type[] Ensures { get; } = ensures;

    /// <summary>
    /// Resources required at invocation.
    /// </summary>
    public Type[] Resources { get; } = resources;

    /// <summary>
    /// Resources supplied while the child runs.
    /// </summary>
    public Type[] Supplies { get; } = supplies;

    /// <summary>
    /// True when every successful result preserves the identity of the child's successful value.
    /// </summary>
    public bool PreservesChild { get; } = preservesChild;

    /// <summary>
    /// Whether the generated leaf completes synchronously.
    /// </summary>
    public bool IsSynchronous { get; set; }

    /// <summary>
    /// Whether the generated leaf has a closed contract with no dependency requirements or facts.
    /// </summary>
    public bool CanReplace { get; set; }
}
