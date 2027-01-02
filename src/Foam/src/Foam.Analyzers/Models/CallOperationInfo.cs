using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record CallOperationInfo(
    LocationInfo Location,
    string? Name,
    EquatableArray<CallArgumentInfo> Arguments,
    int CallIndex) : PlanOperationInfo(Location)
{
    public override PlanOperationKind Kind => PlanOperationKind.Call;

    public StepContract? Imported { get; init; }

    public StepIdentityInfo? PrivateComposition { get; init; }

    public int PrivateConstruction { get; init; }

    public string? PrivateTypeArguments { get; init; }

    public StepIdentityInfo? Constructor { get; init; }

    public string? FactoryName { get; init; }

    /// <summary>
    /// The operation name of a bare call that reaches a user step or a member instead of <c>Foam.Flow</c>.
    /// </summary>
    public string? HiddenOperation { get; init; }

    public bool IsHiddenByMember { get; init; }

    /// <summary>
    /// The member also hides a step named <see cref="HiddenOperation"/> that can take the arguments.
    /// </summary>
    public bool CanStepBehindMemberTakeCall { get; init; }

    /// <summary>
    /// The step that hides <see cref="HiddenOperation"/> cannot take the arguments, so C# binds the call to
    /// <c>Foam.Flow</c>.
    /// </summary>
    public bool IsRejectedByHidingStep { get; init; }

    /// <summary>
    /// One step hides <see cref="HiddenOperation"/>, and <c>Foam.Flow</c> takes as many arguments as the call has.
    /// </summary>
    public bool CanFallBackToFlow { get; init; }

    public FactoryReceiverInfo? FactoryReceiver { get; init; }

    public ExtensionBindingInfo? Extension { get; init; }

    public int? FactoryArity { get; init; }

    public bool IsFactoryMethodGroup { get; init; }

    public bool HasAuthoredBindingError { get; init; }

    public EquatableArray<ConstructedCallInfo> ConstructedTypes { get; init; }

    public bool HasAmbiguousFactory => AmbiguousFactories.Count != 0;

    public EquatableArray<StepIdentityInfo> AmbiguousFactories { get; init; }

    /// <summary>
    /// The choice of C# when the name belongs to several steps.
    /// </summary>
    public OverloadInfo? Overload { get; init; }

    public DiagnosticInfo? BindingDiagnostic { get; init; }

    public string? BoundStepHelper { get; init; }

    public string? HelperResultType { get; init; }

    public bool IsPrivateHelperOnOwner { get; init; }

    public string? Source { get; init; }

    public override TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument)
        => visitor.VisitCall(this, argument);
}
