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
    /// Names of the step's type parameters whose type arguments are facts guaranteed on the returned value.
    /// </summary>
    public string[] EnsuresTypeParameters { get; set; } = [];

    /// <summary>
    /// Facts that the caller must establish on the returned value.
    /// </summary>
    public Type[] RequiresResult { get; set; } = [];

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
    /// Errors of the child, including assignable ones, that never leave this wrapper.
    /// </summary>
    /// <remarks>
    /// The generator writes this property. Set it yourself only on a wrapper whose contract you write by hand.
    /// </remarks>
    public Type[] HandledChildErrors { get; set; } = [];

    /// <summary>
    /// Whether the wrapper can succeed after its child failed. A caller cannot rely on facts that the child
    /// establishes. Set this to true if the wrapper can succeed without running its child.
    /// </summary>
    /// <remarks>
    /// The generator writes this property. Set it yourself only on a wrapper whose contract you write by hand.
    /// </remarks>
    public bool RecoversChild { get; set; }

    /// <summary>
    /// Whether the step returns the value of its child when the child succeeds.
    /// </summary>
    /// <remarks>
    /// The generator writes this property. Set it yourself only on a wrapper whose contract you write by hand.
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool ReturnsChildValue { get; set; }

    /// <summary>
    /// Whether the generated leaf completes synchronously.
    /// </summary>
    public bool IsSynchronous { get; set; }

    /// <summary>
    /// Whether the generated leaf has a closed contract with no dependency requirements or facts.
    /// </summary>
    public bool CanReplace { get; set; }
}
