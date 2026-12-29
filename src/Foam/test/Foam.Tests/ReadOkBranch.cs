using Foam.Tests.FixedExecution;
using static Foam.Flow;
using static Foam.Tests.FixedExecution.Steps;

namespace Foam.Tests;

[Step]
internal sealed partial record ReadOkBranch(int Value, bool Wrap, ExecutionProbe Probe)
{
    private IStep<int> Execute()
        => Wrap
            ? Value == 0
                ? Error(Probe.Error)
                : Ok((IStep<int>)FixedAlternate(Value, Probe))
            : Value == 0
                ? Ok(17)
                : FixedAlternate(Value, Probe);
}
