using static Foam.Flow;
namespace Foam.Tests.FixedExecution;

internal sealed class ExecutionProbe(bool suspend = false, bool reject = false)
{
    private readonly TaskCompletionSource _resume = new();

    public AsyncLocal<int> Ambient { get; } = new();

    public List<string> Events { get; } = [];

    public FixedRejection Error { get; } = new();

    public bool Reject => reject;

    public bool Suspend => suspend;

    public Task Pending => _resume.Task;

    public bool Build(string name)
    {
        Record("build " + name);
        return true;
    }

    public void Record(string name) => Events.Add($"{name}:{Ambient.Value}");

    public void Resume() => _resume.SetResult();
}

internal sealed record FixedRejection;

internal static partial class Stages
{
    [Step]
    internal readonly partial record struct FixedSeed(ExecutionProbe Probe)
    {
        private readonly bool _built = Probe.Build("seed");

        private Result<int> Execute()
        {
            Probe.Record("seed");
            Probe.Ambient.Value = 7;
            return Ok(_built ? 42 : 0);
        }
    }

    [Step]
    internal readonly partial record struct FixedCheck(int Value, ExecutionProbe Probe)
    {
        private readonly bool _built = Probe.Build("check");

        private async ValueTask<Result<Unit>> Execute()
        {
            Probe.Record("check");
            Probe.Ambient.Value = 999;
            if (Probe.Suspend)
            {
                await Probe.Pending.ConfigureAwait(false);
            }

            return _built && Value == 42 && !Probe.Reject ? Ok() : Error(Probe.Error);
        }
    }

    [Step]
    internal readonly partial record struct FixedFinish(int Value, ExecutionProbe Probe)
    {
        private readonly bool _built = Probe.Build("finish");

        private Result<int> Execute()
        {
            Probe.Record("finish");
            return Ok(_built ? Value : 0);
        }
    }
}

[Step]
internal sealed partial record FixedFluent(ExecutionProbe Probe)
{
    private IStep<int> Execute()
        => Stages
            .FixedSeed(Probe)
            .Do(value => Stages.FixedCheck(value, Probe))
            .Then(value => Stages.FixedFinish(value, Probe));
}

[Step]
internal sealed partial record FixedQuery(ExecutionProbe Probe)
{
    private IStep<int> Execute()
        => from value in Stages.FixedSeed(Probe)
           where Stages.FixedCheck(value, Probe)
           from result in Stages.FixedFinish(value, Probe)
           select result;
}

[Step]
internal sealed partial record FixedNested(ExecutionProbe Probe)
{
    private IStep<int> Execute() => new FixedFluent(Probe);
}

[Step]
internal sealed partial record FixedEager(ExecutionProbe Probe, int Value = 42)
{
    private IStep<int> Execute()
        => Stages.FixedSeed(Probe).Then(Stages.FixedFinish(Value, Probe).Then(Stages.FixedFinish(Value, Probe)));
}

[Step]
internal readonly partial record struct LengthOf(string Text)
{
    private Result<int> Execute() => Ok(Text.Length);
}

[Step]
internal readonly partial record struct EchoText(string Text)
{
    private Result<string> Execute() => Ok(Text);
}

[Step]
internal sealed partial record FixedOuterSelection(string Text, ExecutionProbe Probe)
{
    private IStep<int> Execute()
        => new EchoText(Text).Then(outer =>
            (from first in Stages.FixedSeed(Probe) from second in Stages.FixedFinish(first, Probe) select outer).Then(
                selected => new LengthOf(selected)
            )
        );
}

[Step]
internal readonly partial record struct FixedAlternate(int Value, ExecutionProbe Probe) : IStep<Unit>
{
    private static readonly Plan<FixedAlternate, Unit> s_alternatePlan = new(
        PlanNode.LeafAsync<FixedAlternate, Unit>(
            static (ref step, context) => step.ExecuteAlternate(context),
            CallContract.Empty,
            []));

    IPlan<Unit> IStep<Unit>.Plan => s_alternatePlan;

    private ValueTask<Result<Unit>> ExecuteAlternate(StepContext context)
    {
        Probe.Record("alternate");
        return ValueTask.FromResult<Result<Unit>>(Error(Probe.Error));
    }

    private Result<int> Execute() => Value > 0 ? Ok(Value) : Error(Probe.Error);
}

[Step]
internal sealed partial record FixedInterfaceCast(ExecutionProbe Probe)
{
    private IStep<int> Execute()
        => Stages
            .FixedSeed(Probe)
            .Then(value => Stages.FixedFinish(value, Probe).Do((IStep<Unit>)new FixedAlternate(value, Probe)));
}

[Step]
internal sealed partial record FixedExplicitType(ExecutionProbe Probe)
{
    private IStep<int> Execute()
        => Stages
            .FixedSeed(Probe)
            .Then(value => Stages.FixedFinish(value, Probe).Do<int, Unit>(new FixedAlternate(value, Probe)));
}

[Step]
internal sealed partial record FixedWideEager(ExecutionProbe Probe, int Value = 42)
{
    private IStep<int> Execute()
        => Stages
            .FixedCheck(Value, Probe)
            .Then(Stages.FixedFinish(Value, Probe))
            .Then(Stages.FixedFinish(Value, Probe))
            .Then(Stages.FixedFinish(Value, Probe))
            .Then(Stages.FixedFinish(Value, Probe))
            .Then(Stages.FixedFinish(Value, Probe))
            .Then(Stages.FixedFinish(Value, Probe))
            .Then(Stages.FixedFinish(Value, Probe));
}

[Step]
internal sealed partial record FixedWideDeferred(ExecutionProbe Probe)
{
    private IStep<int> Execute()
        => Stages
            .FixedSeed(Probe)
            .Then(value => Stages.FixedFinish(value, Probe))
            .Then(value => Stages.FixedFinish(value, Probe))
            .Then(value => Stages.FixedFinish(value, Probe))
            .Then(value => Stages.FixedFinish(value, Probe))
            .Then(value => Stages.FixedFinish(value, Probe))
            .Then(value => Stages.FixedFinish(value, Probe))
            .Then(value => Stages.FixedFinish(value, Probe));
}
