using Foam.Tests.FixedExecution;
using static Foam.Flow;
using static Foam.Tests.FixedExecution.Steps;
using static Foam.Tests.PlanBindingScenarios.Steps;

namespace Foam.Tests.PlanBindingScenarios;

[Step]
internal readonly partial record struct Increment(int Value, Task<int>? Offset)
{
    private Result<int> Execute() => Ok(Value + 1);
}

[Step]
internal readonly partial record struct DoubleNumber(int Value)
{
    private Result<int> Execute() => Ok(Value * 2);
}

[Step]
internal readonly partial record struct AddOffset(int Value, Task<int>? Offset)
{
    private async ValueTask<Result<int>> Execute()
        => Ok(Value + await (Offset ?? Task.FromResult(0)).ConfigureAwait(false));
}

[Step]
internal sealed partial record IncrementTwice(int Value, Task<int>? Offset = null)
{
    private IStep<int> Execute() => Increment(Value, Offset).Then(value => Increment(value, Offset));
}

[Step]
internal sealed partial record IncrementOnce(int Value, Task<int>? Offset = null)
{
    private IStep<int> Execute() => Increment(Value, Offset);
}

[Step]
internal sealed partial record IncrementAfterOffset(int Value, Task<int> Offset)
{
    private IStep<int> Execute() => AddOffset(Value, Offset).Then(value => Increment(value, Offset));
}

[Step]
internal sealed partial record IncrementAfterNested(int Value, Task<int>? Offset = null)
{
    private IStep<int> Execute() => IncrementTwice(Value, Offset).Then(value => Increment(value, Offset));
}

[Step]
internal sealed partial record IncrementThenProject(int Value, Task<int>? Offset = null)
{
    private IStep<int> Execute() => Increment(Value, Offset).Map(static value => -value);
}

internal sealed record RejectedNumber(int Value);

[Step]
internal readonly partial record struct RejectNegative(int Value)
{
    private Result<int> Execute() => Value < 0 ? Error(new RejectedNumber(Value)) : Ok(Value);
}

[Step]
internal readonly partial record struct RejectBelowTen(int Value)
{
    private Result<int> Execute() => Value < 10 ? Error(new RejectedNumber(Value)) : Ok(Value);
}

[Step]
internal sealed partial record DoubleAfterValidation(int Value)
{
    private IStep<int> Execute() => RejectNegative(Value).Then(value => DoubleNumber(value));
}

internal sealed class NumberConfirmed;

[Step]
internal sealed partial record ConfirmNumber([Ensures<NumberConfirmed>] int Value)
{
    private static bool IsNumberConfirmed([Proves<NumberConfirmed>] int value) => true;

    private IStep<Unit> Execute() => IsNumberConfirmed(Value) ? Ok() : Error("unchecked");
}

[Step]
internal readonly partial record struct UseConfirmedNumber([Requires<NumberConfirmed>] int Value)
{
    private Result<int> Execute() => Ok(Value);
}

[Step]
internal sealed partial record ConfirmThenUse(int Value)
{
    private IStep<int> Execute()
        => DoubleNumber(Value).Do(value => ConfirmNumber(value)).Then(value => UseConfirmedNumber(value));
}

[Step]
internal readonly partial record struct BoundAmbientCheck(int Value, ExecutionProbe Probe)
{
    private readonly bool _built = Probe.Build("check");

    private Result<Unit> Execute()
    {
        Probe.Record("check");
        Probe.Ambient.Value = 999;
        return _built && Value == 42 && !Probe.Reject ? Ok() : Error(Probe.Error);
    }
}

[Step]
internal sealed partial record BoundAmbientPlan(ExecutionProbe Probe)
{
    private IStep<int> Execute()
        => FixedSeed(Probe).Do(value => BoundAmbientCheck(value, Probe)).Then(value => FixedFinish(value, Probe));
}

[Step]
internal readonly partial record struct ApplyTransform(int Value, Func<int, int> Transform)
{
    private Result<int> Execute() => Ok(Transform(Value));
}

[Step]
internal sealed partial record BoundTransforms(int Value, Func<int, int> First, Func<int, int> Second)
{
    private IStep<int> Execute() => ApplyTransform(Value, First).Then(value => ApplyTransform(value, Second));
}
