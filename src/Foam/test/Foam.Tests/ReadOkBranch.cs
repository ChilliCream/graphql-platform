using Foam.Tests.FixedExecution;
using static Foam.Flow;
namespace Foam.Tests;

[Step]
internal sealed partial record ReadOkBranch(int Value, bool Wrap, ExecutionProbe Probe)
{
    private IStep<int> Execute()
        => Wrap
            ? Value == 0
                ? Error(Probe.Error)
                : Ok((IStep<int>)new FixedAlternate(Value, Probe))
            : Value == 0
                ? Ok(17)
                : new FixedAlternate(Value, Probe);
}
