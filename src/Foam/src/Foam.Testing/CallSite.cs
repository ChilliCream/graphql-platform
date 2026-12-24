using System.Collections.Immutable;

namespace Foam.Testing;

/// <summary>
/// Describes a call independently of its root, scope, step, and result type parameters.
/// </summary>
public sealed class CallSite
{
    internal CallSite(
        PlanNode node,
        Type stepType,
        ImmutableArray<ParameterNode> parametersRead,
        CallContract? contract,
        ImmutableArray<Type> declaredErrors)
    {
        Node = node;
        StepType = stepType;
        ParametersRead = parametersRead;
        Contract = contract;
        DeclaredErrors = declaredErrors;
    }

    /// <summary>
    /// Gets the original node, which can distinguish otherwise identical calls.
    /// </summary>
    public PlanNode Node { get; }

    /// <summary>
    /// Gets the source location, if the call has one.
    /// </summary>
    public SourceLocation? Location => Node.Location;

    /// <summary>
    /// Gets the static generic step type of the call node. It may be an interface or base type,
    /// not the runtime type of the constructed step.
    /// </summary>
    public Type StepType { get; }

    /// <summary>
    /// Gets the result type declared by the call.
    /// </summary>
    public Type ResultType => Node.Type;

    /// <summary>
    /// Gets the scope parameters that the call factory reads.
    /// </summary>
    public ImmutableArray<ParameterNode> ParametersRead { get; }

    /// <summary>
    /// Gets the declared dependencies of the call, if known.
    /// </summary>
    public CallContract? Contract { get; }

    /// <summary>
    /// Gets the error tags declared by the call.
    /// </summary>
    public ImmutableArray<Type> DeclaredErrors { get; }
}
