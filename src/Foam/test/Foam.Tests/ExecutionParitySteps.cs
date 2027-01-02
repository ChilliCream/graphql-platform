using System.Runtime.CompilerServices;
using static Foam.Flow;
namespace Foam.Tests.ExecutionParity;

internal sealed record ParityValue(int Id);

internal record ParityMissing(int Id);

internal sealed record ParityMissingDetail(int Id) : ParityMissing(Id);

internal sealed record ParityDenied(int Id);

internal static partial class Parts
{
    [Step]
    internal readonly partial record struct ParityRead(int Id)
    {
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        private async ValueTask<Result<ParityValue>> Execute(
            ParityServices services,
            CancellationToken cancellationToken)
        {
            var result = await services.ReadAsync(Id, cancellationToken).ConfigureAwait(false);
            return Ok(result.Value);
        }
    }
}

internal sealed class SuppliedParityRead : IStep<ParityValue>
{
    private static readonly Plan<SuppliedParityRead, ParityValue> s_plan = new(
        PlanNode.LeafAsync<SuppliedParityRead, ParityValue>(
            static (ref step, context) => step.Execute(context),
            CallContract.Empty,
            []));

    IPlan<ParityValue> IStep<ParityValue>.Plan => s_plan;

    private ValueTask<Result<ParityValue>> Execute(StepContext context)
        => context.Get<ParityServices>().ReadAsync(4, context.CancellationToken);
}

[Step]
internal sealed partial record SuppliedReadParity(IStep<ParityValue> Next)
{
    private IStep<ParityValue> Execute() => Next.Then(value => Parts.ParityFinish(value, value.Id));
}

internal static partial class Parts
{
    [Step]
    internal readonly partial record struct ParityCheck(int Id)
    {
        private Result<Unit> Execute(ParityServices services)
        {
            var probe = services.Probe;
            probe.Record("check", Id);
            probe.Ambient.Value = 999;
            return probe.RejectCheck ? Error<ParityMissing>(probe.Missing) : Ok();
        }
    }

    [Step]
    internal readonly partial record struct ParityFinish(ParityValue Value, int Id)
    {
        private Result<ParityValue> Execute(ParityServices services)
        {
            services.Probe.Record("finish", Id);
            return Ok(Value);
        }
    }

    [Step]
    internal sealed partial record ParityChecked(ParityProbe Probe)
    {
        private IStep<ParityValue> Execute()
            => Parts.ParityRead(Probe.Build("read", 4)).Do(value => Parts.ParityCheck(Probe.Build("check", value.Id)));
    }
}

[Step]
internal sealed partial record FluentParity(ParityProbe Probe)
{
    private IStep<ParityValue> Execute()
        => Parts.ParityChecked(Probe).Then(value => Parts.ParityFinish(value, Probe.Build("finish", value.Id)));
}

[Step]
internal sealed partial record QueryParity(ParityProbe Probe)
{
    private IStep<ParityValue> Execute()
        => from value in Parts.ParityChecked(Probe)
           from result in Parts.ParityFinish(value, Probe.Build("finish", value.Id))
           select result;
}

internal static partial class Parts
{
    [Step]
    internal readonly partial record struct ParityLookup(int Id, bool IsMissing, bool UseDerivedTag)
    {
        private Result<ParityValue?> Execute(ParityServices services)
        {
            var probe = services.Probe;
            probe.Record("lookup", Id);
            if (!IsMissing)
            {
                return Ok<ParityValue?>(probe.Value);
            }

            return UseDerivedTag ? Error(probe.Missing) : Error<ParityMissing>(probe.Missing);
        }
    }

    [Step]
    internal readonly partial record struct ParityRecover(int Id, ParityMissing Missing, bool RejectRecovery)
    {
        private Result<ParityValue?> Execute(ParityServices services)
        {
            var probe = services.Probe;
            probe.Record("recover", Id);
            probe.RecoveryInput = Missing;
            return RejectRecovery ? Error(probe.Denied) : Ok<ParityValue?>(null);
        }
    }
}

[Step]
internal sealed partial record TypedRecoveryParity(
    ParityProbe Probe,
    bool IsMissing,
    bool UseDerivedTag,
    bool RejectRecovery)
{
    private IStep<ParityValue?> Execute()
        => Parts
            .ParityLookup(Probe.Build("primary", 4), IsMissing, UseDerivedTag)
            .OrElse(failure =>
                failure switch
                {
                    ParityMissing missing => Parts.ParityRecover(
                        Probe.Build("recovery", missing.Id),
                        missing,
                        RejectRecovery),
                    _ => failure
                }
            );
}

[Step]
internal sealed partial record EagerSequenceParity(ParityProbe Probe, bool IsMissing)
{
    private IStep<ParityValue?> Execute()
        => Parts
            .ParityLookup(Probe.Build("primary", 4), IsMissing, false)
            .Then(Parts.ParityLookup(Probe.Build("secondary", 7), false, false));
}

[Step]
internal sealed partial record ConditionalParity(ParityProbe Probe, bool UsePrimary)
{
    private IStep<ParityValue?> Execute()
        => UsePrimary
            ? Parts.ParityLookup(Probe.Build("primary", 4), false, false)
            : Parts.ParityLookup(Probe.Build("secondary", 7), false, false);
}
