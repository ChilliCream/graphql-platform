using static Foam.Flow;
using static Foam.Tests.ExecutionParity.Steps;

namespace Foam.Tests.ExecutionParity;

[Step]
internal readonly partial record struct SeedAmbient(ParityProbe Probe)
{
    private Result<int> Execute()
    {
        Probe.Record("seed", 4);
        Probe.Ambient.Value = 7;
        return Ok(4);
    }
}

[Step]
internal readonly partial record struct SetAmbient(ParityProbe Probe, int Input)
{
    private Result<Unit> Execute()
    {
        Probe.Record("set", Input);
        Probe.Ambient.Value = 999;
        return Ok();
    }
}

[Step]
internal readonly partial record struct ReadAmbient(ParityProbe Probe, int Input)
{
    private Result<int> Execute()
    {
        Probe.Record("read", Input);
        return Ok(Probe.Ambient.Value);
    }
}

[Step]
internal sealed partial record SynchronousAmbientWithMethods(ParityProbe Probe)
{
    private IStep<int> Execute()
        => SeedAmbient(Probe)
            .Do(value => SetAmbient(Probe, value))
            .Then(value => ReadAmbient(Probe, value));
}

[Step]
internal sealed partial record SynchronousAmbientWithLinq(ParityProbe Probe)
{
    private IStep<int> Execute()
        => from value in SeedAmbient(Probe)
           where SetAmbient(Probe, value)
           from result in ReadAmbient(Probe, value)
           select result;
}
