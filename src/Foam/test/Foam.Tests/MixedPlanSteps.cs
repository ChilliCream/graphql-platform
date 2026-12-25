using static Foam.Flow;
using static Foam.Tests.MixedPlanScenarios.Steps;

namespace Foam.Tests.MixedPlanScenarios;

internal sealed class MixedPlanProbe
{
    private readonly TaskCompletionSource _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public AsyncLocal<int> Ambient { get; } = new();

    public List<(int Stage, int Ambient)> Visits { get; } = [];

    public Task Pending => _resume.Task;

    public void Visit(int stage)
    {
        Visits.Add((stage, Ambient.Value));
        Ambient.Value = stage;
    }

    public void Resume() => _resume.SetResult();
}

[Step]
internal readonly partial record struct MixedIncrement(MixedPlanProbe Probe, int Value, int Stage)
{
    private Result<int> Execute()
    {
        Probe.Visit(Stage);
        return Ok(Value + Stage);
    }
}

[Step]
internal readonly partial record struct MixedAwait(MixedPlanProbe Probe, int Value, int Stage)
{
    private async ValueTask<Result<int>> Execute()
    {
        Probe.Visit(Stage);
        await Probe.Pending.ConfigureAwait(false);
        return Ok(Value + Stage);
    }
}

[Step]
internal sealed partial record MixedPlan(
    MixedPlanProbe Probe,
    int Value = 0,
    int FirstStage = 1,
    int SecondStage = 2,
    int ThirdStage = 3,
    int FourthStage = 4,
    int FifthStage = 5)
{
    private IStep<int> Execute()
        => MixedIncrement(Probe, Value, FirstStage)
            .Then(value => MixedIncrement(Probe, value, SecondStage))
            .Then(value => MixedAwait(Probe, value, ThirdStage))
            .Then(value => MixedIncrement(Probe, value, FourthStage))
            .Then(value => MixedIncrement(Probe, value, FifthStage));
}

[Step]
internal sealed partial record MixedPlanWithNestedGroup(
    MixedPlanProbe Probe,
    int Value = 0,
    int FirstStage = 1,
    int SecondStage = 2,
    int ThirdStage = 3,
    int FourthStage = 4)
{
    private IStep<int> Execute()
        => MixedAwait(Probe, Value, FirstStage)
            .Then(value => MixedIncrement(Probe, value, SecondStage)
                .Then(next => MixedIncrement(Probe, next, ThirdStage)))
            .Then(value => MixedAwait(Probe, value, FourthStage));
}

[Step]
internal sealed partial record RightNestedMixedPlan(
    MixedPlanProbe Probe,
    int Value = 0,
    int FirstStage = 1,
    int SecondStage = 2,
    int ThirdStage = 3,
    int FourthStage = 4,
    int FifthStage = 5,
    int SixthStage = 6)
{
    private IStep<int> Execute()
        => MixedIncrement(Probe, Value, FirstStage)
            .Then(one => MixedIncrement(Probe, one, SecondStage)
                .Then(two => MixedAwait(Probe, two, ThirdStage)
                    .Then(three => MixedIncrement(Probe, three, FourthStage)
                        .Then(four => MixedIncrement(Probe, four, FifthStage)
                            .Then(five => MixedAwait(Probe, five, SixthStage))))));
}

[Step]
internal sealed partial record MixedAmbientCaller(MixedPlanProbe Probe)
{
    private IStep<int> Execute() => MixedPlan(Probe).Map(static value => value);
}

[Step]
internal sealed partial record MixedAmbientMap(MixedPlanProbe Probe)
{
    private IStep<int> Execute()
        => MixedIncrement(Probe, 0, 1)
            .Then(value => MixedAwait(Probe, value, 2))
            .Map(_ => Probe.Ambient.Value);
}
