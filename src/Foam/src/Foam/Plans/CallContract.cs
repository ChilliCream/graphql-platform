using System.Collections.Immutable;
using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Foam;

/// <summary>
/// The dependencies declared for a call. Resource and condition names in <see cref="RequiresResources"/>,
/// <see cref="OptionalResources"/>, <see cref="ProvidesResources"/>, <see cref="RequiresScope"/>,
/// <see cref="EnsuresResult"/>, and <see cref="RequiresResult"/> use C# names.
/// </summary>
public sealed record CallContract
{
    /// <summary>
    /// A contract with no visible dependency requirements.
    /// </summary>
    public static CallContract Empty { get; } = new();

    /// <summary>
    /// The service registration keys declared for this call. A composition call carries no keys.
    /// Follow <see cref="CallNode{TRoot,TStep,TResult}.Plan"/> to inspect the callee's dependencies.
    /// </summary>
    public ImmutableArray<Type> Services { get; init; } = [];

    /// <summary>
    /// The authored step type when the call node uses a more general dispatch type.
    /// </summary>
    public Type? StepType { get; init; }

    /// <summary>
    /// Whether the call itself has complete service dependency information. A composition call
    /// carries no keys. Follow <see cref="CallNode{TRoot,TStep,TResult}.Plan"/> to check the callee's service information.
    /// It is false for a call of a leaf of another assembly, also when <see cref="LeafPlan"/> declares its services.
    /// </summary>
    public bool HasCompleteServices { get; init; } = true;

    /// <summary>
    /// Returns the root of the plan that a called leaf of another assembly publishes. That plan declares the
    /// services of the leaf, and validation reports them at this call.
    /// The Foam source generator writes it. Do not set it in your own code.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [JsonIgnore]
    public Func<PlanNode>? LeafPlan { get; init; }

    /// <summary>
    /// The zero-based position in the enclosing step's primary constructor of the input this call dispatches,
    /// or -1 for an ordinary call.
    /// Validation requires the calling plan to expose the child before this dispatch is covered.
    /// For a factory call, Foam emits coverage only when it knows the factory forwards its inputs
    /// in primary-constructor order.
    /// </summary>
    public int DispatchedChildInput { get; init; } = -1;

    /// <summary>
    /// Resources that the caller must supply.
    /// </summary>
    public ImmutableArray<string> RequiresResources { get; init; } = [];

    /// <summary>
    /// Resources that the plan can use when a surrounding scope supplies them.
    /// </summary>
    public ImmutableArray<string> OptionalResources { get; init; } = [];

    /// <summary>
    /// Resources supplied to the operation's child.
    /// </summary>
    public ImmutableArray<string> ProvidesResources { get; init; } = [];

    /// <summary>
    /// Conditions required of the surrounding scope.
    /// </summary>
    public ImmutableArray<string> RequiresScope { get; init; } = [];

    /// <summary>
    /// Conditions guaranteed on a successful result.
    /// </summary>
    public ImmutableArray<string> EnsuresResult { get; init; } = [];

    /// <summary>
    /// Conditions that the caller must establish on a successful result.
    /// </summary>
    public ImmutableArray<string> RequiresResult { get; init; } = [];

    /// <summary>
    /// Known input conditions, associated with the target parameter names.
    /// </summary>
    public ImmutableArray<PlanCondition> InputConditions { get; init; } = [];
}
