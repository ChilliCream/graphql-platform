using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

/// <summary>
/// The shape of one partial record. No compiler symbols cross the inspection boundary.
/// </summary>
internal sealed record RecordInfo(
    ExecutionMethodKind Kind,
    string Declaration,
    string Visibility,
    string RuntimeValue,
    string SourceFile)
{
    public string? PrivateCompositionOwner { get; init; }

    public StepGroupInfo? Group { get; init; }

    public bool OmitFactory { get; init; }

    public EquatableArray<string> ExternAliases { get; init; }

    public string? TypeParameters { get; init; }

    public string TypeParameterConstraints { get; init; } = "";

    public EquatableArray<ExecutionParameterInfo> ExecutionParameters { get; init; }

    public MediatorMessageInfo? Message { get; init; }

    public LocationInfo? PlanLocation { get; init; }

    // The value type as an error would be named: without a nullable wrapper.
    public string ValueWithoutNullable { get; init; } = "";

    public RecordFlags Flags { get; init; }
}
