using Foam.Testing;
using static Foam.Flow;

namespace Foam.Tests;

public sealed class CompiledCancellationSweepTests
{
    [Theory]
    [InlineData("recover source", "source")]
    [InlineData("recover handler", "handler")]
    [InlineData("map error", "source")]
    [InlineData("conditional true", "arm")]
    [InlineData("conditional false", null)]
    [InlineData("switch match", "arm")]
    [InlineData("switch default", null)]
    [InlineData("map and do", null)]
    [InlineData("ok", null)]
    [InlineData("fail", null)]
    [InlineData("wrapper", "child")]
    public async Task RunAsync_Should_MatchTheWalk_When_CanceledAtEachEvent(string scenario, string? suspended)
    {
        // arrange
        using var baseline = new CancellationSweepProbe(-1, null);
        if (scenario == "wrapper")
        {
            Assert.True(CancellationSweep.SweepWrapper.Plan.Root.HasCompiledMethod);
        }

        // act
        await (scenario switch
        {
            "recover source" or "recover handler" => Sweep(SweptRecovery.Plan, static p => new SweptRecovery(p)),
            "map error" => Sweep(SweptMapError.Plan, static p => new SweptMapError(p)),
            "conditional true" => Sweep(SweptConditional.Plan, static p => new SweptConditional(p, true)),
            "conditional false" => Sweep(SweptConditional.Plan, static p => new SweptConditional(p, false)),
            "switch match" => Sweep(SweptSwitch.Plan, static p => new SweptSwitch(p, true)),
            "switch default" => Sweep(SweptSwitch.Plan, static p => new SweptSwitch(p, false)),
            "map and do" => Sweep(SweptMapAndDo.Plan, static p => new SweptMapAndDo(p)),
            "ok" => Sweep(SweptOk.Plan, static p => new SweptOk(p)),
            "fail" => Sweep(SweptFail.Plan, static p => new SweptFail(p)),
            _ => Sweep(SweptWrapperCaller.Plan, static p => new SweptWrapperCaller(p))
        });

        async Task Sweep<T, TResult>(Plan<T, TResult> plan, Func<CancellationSweepProbe, T> create) where T : IStep<TResult>
        {
            await StepRuntime.Default.RunAsync(
                plan,
                create(baseline),
                StepRuntime.Default.CreateContext(cancellationToken: baseline.Token));
            Assert.NotEmpty(baseline.Events);
            for (var i = 0; i <= baseline.Events.Count; i++)
            {
                await Compare(i, null);
            }
            if (suspended is not null)
            {
                await Compare(-1, suspended);
            }

            async Task Compare(int cancelAfter, string? gate)
            {
                using var compiled = new CancellationSweepProbe(cancelAfter, gate);
                using var walked = new CancellationSweepProbe(cancelAfter, gate);
                var runs = new Queue<CancellationSweepProbe>([compiled, walked]);
                var report = await PlanParity.CompareAsync(plan, () => runs.Dequeue().Observe(create));

                // assert
                Assert.True(report.HasCompiledRoot);
                Assert.True(report.Differences.IsEmpty,
                    $"{scenario}, after {cancelAfter} events, gate {gate}: {string.Join("; ", report.Differences)}");
                if (gate is not null)
                {
                    Assert.Equal(TaskStatus.Canceled, compiled.Task!.Status);
                    Assert.Equal(TaskStatus.Canceled, walked.Task!.Status);
                }
            }
        }
    }
}

[Step]
internal sealed partial record SweptRecovery(CancellationSweepProbe Probe)
{
    private IStep<int> Execute()
        => CancellationSweep
            .SweepFallible(Probe, Probe.Add("build source"))
            .OrElse(failure =>
                failure switch
                {
                    string => CancellationSweep.SweepGated(Probe, Probe.Build("handler")),
                    _ => failure
                }
            )
            .Then(value => Ok(Probe.Add("after", value)));
}

[Step]
internal sealed partial record SweptMapError(CancellationSweepProbe Probe)
{
    private IStep<int> Execute()
        => CancellationSweep
            .SweepFallible(Probe, Probe.Add("build source"))
            .MapError(failure =>
                failure switch
                {
                    string error => new SweptMapped(Probe.Add("map error", error.Length)),
                    _ => failure
                }
            );
}

internal sealed record SweptMapped(int Length);

[Step]
internal sealed partial record SweptConditional(CancellationSweepProbe Probe, bool Selected)
{
    private IStep<int> Execute()
        => Probe.Add("test", Selected)
            ? CancellationSweep.SweepGated(Probe, Probe.Build("arm"))
            : CancellationSweep.SweepGated(Probe, Probe.Build("other"));
}

[Step]
internal sealed partial record SweptSwitch(CancellationSweepProbe Probe, bool Selected)
{
    private IStep<int> Execute()
        => Probe.Add("select", Selected) switch
        {
            true => CancellationSweep.SweepGated(Probe, Probe.Build("arm")),
            false => CancellationSweep.SweepGated(Probe, Probe.Build("other"))
        };
}

[Step]
internal sealed partial record SweptMapAndDo(CancellationSweepProbe Probe)
{
    private IStep<int> Execute()
        => CancellationSweep
            .SweepGated(Probe, Probe.Build("source"))
            .Do(_ => CancellationSweep.SweepAction(Probe, Probe.Build("action")))
            .Map(value => Probe.Add("map", value));
}

[Step]
internal sealed partial record SweptOk(CancellationSweepProbe Probe)
{
    private IStep<int> Execute()
        => CancellationSweep.SweepGated(Probe, Probe.Build("source")).Then(value => Ok(Probe.Add("ok", value)));
}

[Step]
internal sealed partial record SweptFail(CancellationSweepProbe Probe)
{
    private IStep<Unit> Execute()
        => CancellationSweep
            .SweepGated(Probe, Probe.Build("source"))
            .Then<int, Result<Unit>>(value => Error(Probe.Add("fail", value)));
}

[Step]
internal sealed partial record SweptWrapperCaller(CancellationSweepProbe Probe)
{
    private IStep<int> Execute() => CancellationSweep.SweepGated(Probe, Probe.Build("child")).SweepWrapper(Probe);
}

internal static partial class CancellationSweep
{
    [Step]
    internal sealed partial record SweepWrapper(IStep<int> Child, CancellationSweepProbe Probe)
    {
        private IStep<int> Execute()
            => CancellationSweep
                .SweepAction(Probe, Probe.Build("wrapper before"))
                .Then(_ => Child)
                .Do(_ => CancellationSweep.SweepAction(Probe, Probe.Build("wrapper after")));
    }

    [Step]
    internal sealed partial record SweepGated(CancellationSweepProbe Probe, string Name)
    {
        private ValueTask<int> Execute(CancellationToken cancellationToken) => Probe.Run(Name, cancellationToken);
    }

    [Step]
    internal sealed partial record SweepFallible(CancellationSweepProbe Probe, string Build)
    {
        private async ValueTask<Result<int>> Execute(CancellationToken cancellationToken)
        {
            await Probe.Run("source", cancellationToken).ConfigureAwait(false);
            return Error("missing");
        }
    }

    [Step]
    internal sealed partial record SweepAction(CancellationSweepProbe Probe, string Name)
    {
        private void Execute() => Probe.Add($"run {Name}");
    }
}

internal sealed class CancellationSweepProbe(int cancelAfter, string? suspendAt) : IDisposable
{
    private readonly CancellationTokenSource _source = new();
    private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _entered;

    public List<string> Events { get; } = [];

    public CancellationToken Token => _source.Token;

    public Task? Task { get; private set; }

    public string Build(string name)
    {
        Add($"build {name}");
        return name;
    }

    public string Add(string name) => Add(name, name);

    public T Add<T>(string name, T value)
    {
        Events.Add(name);
        if (Events.Count == cancelAfter)
        {
            _source.Cancel();
        }
        return value;
    }

    public async ValueTask<int> Run(string name, CancellationToken cancellationToken)
    {
        Add($"run {name}");
        if (name == suspendAt)
        {
            _entered = true;
            await _gate.Task.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        return 42;
    }

    public PlanExecutionProbe<T> Observe<T>(Func<CancellationSweepProbe, T> create)
    {
        if (cancelAfter == 0)
        {
            _source.Cancel();
        }
        return new(create(this), StepRuntime.Default.CreateContext(cancellationToken: Token))
        {
            EventSnapshot = () => Events,
            ExceptionIdentity = error => error is OperationCanceledException canceled
                && canceled.CancellationToken == Token ? "request cancellation" : null,
            CompareCompletionAtReturn = suspendAt is not null,
            TaskDriver = task =>
            {
                Task = task;
                if (suspendAt is not null)
                {
                    Assert.True(_entered);
                    Assert.False(task.IsCompleted);
                    _source.Cancel();
                    _gate.SetResult();
                }
            }
        };
    }

    public void Dispose() => _source.Dispose();
}
