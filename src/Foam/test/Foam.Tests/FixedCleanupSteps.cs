using static Foam.Flow;
using static Foam.Tests.Steps;

namespace Foam.Tests;

internal sealed record FixedCleanupProbe(
    Func<StepContext, ValueTask<Result<int>>> RunBody,
    Func<int, int> ConstructTail,
    Action<int> RunTail);

[Step]
internal sealed partial record FixedCleanupSequence(FixedCleanupProbe Probe)
{
    private IStep<int> Execute()
        => FixedCleanupBody(Probe)
            .Do(value => FixedCleanupTail(value, Probe))
            .Then(value => FixedCleanupFinish(value, Probe));
}

[Step]
internal sealed partial record FixedCleanupBody(FixedCleanupProbe Probe)
{
    private async ValueTask<Result<int>> Execute(StepContext context)
        => Ok((await Probe.RunBody(context).ConfigureAwait(false)).Value);
}

[Step]
internal sealed partial record FixedCleanupTail(int Value, FixedCleanupProbe Probe)
{
    private readonly int _value = Probe.ConstructTail(Value);

    private Result<Unit> Execute()
    {
        Probe.RunTail(_value);
        return Ok();
    }
}

[Step]
internal sealed partial record FixedCleanupFinish(int Value, FixedCleanupProbe Probe)
{
    private Result<int> Execute()
    {
        Probe.RunTail(Value);
        return Ok(Value);
    }
}
