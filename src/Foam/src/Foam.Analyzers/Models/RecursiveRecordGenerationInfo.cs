using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

// Keep the group on recursive records only: ordinary records retain their allocation size.
internal sealed record RecursiveRecordGenerationInfo : RecordGenerationInfo
{
    public RecursiveRecordGenerationInfo(
        RecordInfo shape,
        StepContract contract,
        PlanOperationInfo? plan,
        EquatableArray<StepIdentityInfo> members) : base(shape, contract, plan)
    {
        Members = members;
    }

    public EquatableArray<StepIdentityInfo> Members { get; }
}
