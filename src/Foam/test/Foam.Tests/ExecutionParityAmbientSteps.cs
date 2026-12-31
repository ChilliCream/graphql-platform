using static Foam.Flow;
namespace Foam.Tests.ExecutionParity;

internal static partial class Parts
{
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
}

[Step]
internal sealed partial record SynchronousAmbientWithMethods(ParityProbe Probe)
{
    private IStep<int> Execute()
        => Parts
            .SeedAmbient(Probe)
            .Do(value => Parts.SetAmbient(Probe, value))
            .Then(value => Parts.ReadAmbient(Probe, value));
}

[Step]
internal sealed partial record SynchronousAmbientWithLinq(ParityProbe Probe)
{
    private IStep<int> Execute()
        => from value in Parts.SeedAmbient(Probe)
           where Parts.SetAmbient(Probe, value)
           from result in Parts.ReadAmbient(Probe, value)
           select result;
}
