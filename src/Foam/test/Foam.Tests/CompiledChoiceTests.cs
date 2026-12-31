using Foam.Testing;
using static Foam.Flow;
using static Foam.Tests.ChoiceStepsExtensions;

namespace Foam.Tests;

public sealed class CompiledChoiceTests
{
    [Theory]
    [InlineData(false, 0, -1, "source")]
    [InlineData(false, 1, 10, "source", "selected")]
    [InlineData(false, 2, 20, "source", "default")]
    [InlineData(false, 3, 30)]
    [InlineData(false, 10, 40, "source")]
    [InlineData(true, 0, -1, "create:source", "run:source")]
    [InlineData(true, 1, 10, "create:source", "run:source", "create:selected", "run:selected")]
    [InlineData(true, 2, 20, "create:source", "run:source", "create:route", "run:route", "create:outer", "run:outer")]
    [InlineData(true, 3, 30)]
    [InlineData(true, 10, 40, "create:source", "run:source")]
    public async Task Generate_Should_CompileRecoveryAndBranches_When_TheyAreNested(
        bool synchronous, int input, int expected, params string[] order)
    {
        // arrange
        var failure = new UnmatchedChoiceError();
        var compiledProbe = new SyncChoiceProbe();
        var walkedProbe = new SyncChoiceProbe();
        var compiledCalls = compiledProbe.Events;
        var walkedCalls = walkedProbe.Events;

        // act
        var (compiled, nodes) = synchronous
            ? await Compare(SyncCompiledChoice.Plan, new(input, failure, compiledProbe), new(input, failure, walkedProbe))
            : await Compare(CompiledChoice.Plan, new(input, failure, compiledCalls), new(input, failure, walkedCalls));

        // assert
        Assert.Equal(order, compiledCalls);
        Assert.Equal(compiledCalls, walkedCalls);
        Assert.Equal(nodes.IsOk, compiled.IsOk);
        if (expected < 0)
        {
            Assert.Same(failure, compiled.Error.Value);
            Assert.Same(compiled.Error.Value, nodes.Error.Value);
            Assert.Equal(typeof(UnmatchedChoiceError), compiled.Error.Type);
            Assert.Equal(compiled.Error.Type, nodes.Error.Type);
        }
        else
        {
            Assert.Equal(expected, compiled.Value);
            Assert.Equal(compiled.Value, nodes.Value);
        }
    }

    [Fact]
    public async Task RunAsync_Should_ResumeWithTheHandler_When_TheSourceIsATerminalFail()
    {
        // arrange
        var plan = CompiledTerminalRecovery.Plan;
        var step = new CompiledTerminalRecovery();
        Assert.True(plan.Root.HasCompiledMethod);

        // act
        var compiled = await StepRuntime.Default.RunAsync(plan, step, default);
        var nodes = await StepRuntime.Default.RunAsync(plan.WithoutCompiledMethods(), step, default);

        // assert
        Assert.Equal(7, compiled.Value);
        Assert.Equal(compiled.Value, nodes.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task RunAsync_Should_UseTheCompiledMethod_When_OnlyTheRecoveryPlanIsSynchronous(int input)
    {
        // arrange
        var plan = SyncCompiledChoice.Plan;
        var walked = plan.WithoutCompiledMethods();
        var failure = new UnmatchedChoiceError();
        var originalProbe = new SyncChoiceProbe();
        var walkedProbe = new SyncChoiceProbe();
        Assert.True(plan.Root.IsSynchronous);
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.False(walked.Root.HasCompiledMethod);

        // act
        var original = await Run(plan, originalProbe);
        var nodes = await Run(walked, walkedProbe);

        // assert
        Assert.Equal(input == 0 ? ["create:source", "run:source"] : ["create:source", "run:source", "create:selected", "run:selected"], originalProbe.Events);
        Assert.Equal(originalProbe.Events, walkedProbe.Events);
        if (input == 0)
        {
            Assert.Same(failure, original.Error.Value);
            Assert.Same(failure, nodes.Error.Value);
            Assert.Equal(typeof(UnmatchedChoiceError), original.Error.Type);
            Assert.Equal(original.Error.Type, nodes.Error.Type);
        }
        else
        {
            Assert.Equal(10, original.Value);
            Assert.Equal(original.Value, nodes.Value);
        }

        ValueTask<Result<int>> Run(Plan<SyncCompiledChoice, int> form, SyncChoiceProbe probe)
        {
            var step = new SyncCompiledChoice(input, failure, probe);
            return StepRuntime.Default.RunAsync(form, step, default);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public async Task RunAsync_Should_PreserveCancellationAdmission_When_NestedRecoveryAndSwitchRun(int cancelAfter)
    {
        // arrange
        using var originalCancellation = new CancellationTokenSource();
        using var walkedCancellation = new CancellationTokenSource();
        var original = Probe(originalCancellation);
        var walked = Probe(walkedCancellation);
        var next = 0;
        PlanExecutionProbe<SyncCompiledChoice>[] probes = [original, walked];
        string[] events = ["create:source", "run:source", "create:route", "run:route", "create:outer", "run:outer"];

        // act
        var report = await PlanParity.CompareAsync(SyncCompiledChoice.Plan, () => probes[next++]);

        // assert
        Assert.True(report.HasCompiledRoot);
        Assert.Empty(report.Differences);
        Assert.Equal(events.Take(cancelAfter), original.Request.Probe.Events);
        Assert.Equal(events.Take(cancelAfter), walked.Request.Probe.Events);

        PlanExecutionProbe<SyncCompiledChoice> Probe(CancellationTokenSource cancellation)
        {
            if (cancelAfter == 0)
            {
                cancellation.Cancel();
            }
            var probe = new SyncChoiceProbe(count =>
            {
                if (count == cancelAfter)
                {
                    cancellation.Cancel();
                }
            });
            return new(new(2, new(), probe), StepRuntime.Default.CreateContext(cancellationToken: cancellation.Token))
            {
                EventSnapshot = () => probe.Events,
                ExceptionIdentity = error => error is OperationCanceledException ? "cancellation admission" : null
            };
        }
    }

    private static async Task<(Result<int> Compiled, Result<int> Walked)> Compare<TRoot>(
        Plan<TRoot, int> plan, TRoot original, TRoot nodes) where TRoot : IStep<int>
    {
        Assert.True(plan.Root.HasCompiledMethod);
        var walked = plan.WithoutCompiledMethods();
        Assert.False(walked.Root.HasCompiledMethod);
        return (
            await StepRuntime.Default.RunAsync(plan, original, default),
            await StepRuntime.Default.RunAsync(walked, nodes, default));
    }

    [Theory]
    [InlineData(false, true, false, "test", "argument")]
    [InlineData(false, true, true, "test", "argument", "run")]
    [InlineData(false, false, false, "test", "argument")]
    [InlineData(false, false, true, "test", "argument", "run")]
    [InlineData(true, true, false, "argument", "test")]
    [InlineData(true, true, true, "argument", "test", "run")]
    [InlineData(true, false, false, "argument", "test")]
    [InlineData(true, false, true, "argument", "test", "run")]
    public async Task RunAsync_Should_EvaluateWhenArgumentsInWrittenOrder_When_ExecutingAPlan(
        bool actionFirst,
        bool compiled,
        bool condition,
        params string[] expected)
    {
        // arrange
        var calls = new List<string>();
        var step = new OrderedWhen(actionFirst, condition, calls);
        var plan = OrderedWhen.Plan;
        Assert.True(plan.Root.HasCompiledMethod);
        var selected = compiled ? plan : plan.WithoutCompiledMethods();
        Assert.Equal(compiled, selected.Root.HasCompiledMethod);

        // act
        var result = await StepRuntime.Default.RunAsync(selected, step, default);

        // assert
        Assert.True(result.IsOk);
        Assert.Equal(expected, calls);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task RunAsync_Should_PreserveWhenAdmission_When_TheTestCancels(bool selected, bool cancelInTest)
    {
        // arrange
        var plan = CompiledWhen.Plan;
        Assert.True(plan.Root.HasCompiledMethod);

        // act
        var compiled = await Run(plan);
        var nodes = await Run(plan.WithoutCompiledMethods());

        // assert
        Assert.Equal(selected && !cancelInTest ? ["test", "action"] : ["test"], compiled);
        Assert.Equal(compiled, nodes);

        async Task<List<string>> Run(Plan<CompiledWhen, Unit> form)
        {
            using var cancellation = new CancellationTokenSource();
            var probe = new ChoiceProbe(cancellation) { Selected = selected, CancelInTest = cancelInTest };
            var context = StepRuntime.Default.CreateContext(cancellationToken: cancellation.Token);
            if (cancelInTest)
            {
                var thrown = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    context.Runtime.RunAsync(form, new CompiledWhen(probe), context).AsTask()
                );
                Assert.Equal(cancellation.Token, thrown.CancellationToken);
            }
            else
            {
                Assert.True((await context.Runtime.RunAsync(form, new CompiledWhen(probe), context)).IsOk);
            }
            return probe.Calls;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_TranslateOnlyFailure_When_TheSourceReturnsAfterCancellation(bool fail)
    {
        // arrange
        var plan = CompiledTranslation.Plan;
        Assert.True(plan.Root.HasCompiledMethod);

        // act
        var compiled = await Run(plan);
        var nodes = await Run(plan.WithoutCompiledMethods());

        // assert
        Assert.Equal(fail ? ["source", "map"] : ["source"], compiled.Calls);
        Assert.Equal(compiled.Calls, nodes.Calls);
        Assert.Equal(!fail, compiled.Result.IsOk);
        Assert.Equal(compiled.Result.IsOk, nodes.Result.IsOk);
        if (fail)
        {
            Assert.Equal(typeof(ChoiceMapped), compiled.Result.Error.Type);
            Assert.Equal(compiled.Result.Error.Type, nodes.Result.Error.Type);
            Assert.Equal(new ChoiceMapped(7), compiled.Result.Error.Value);
            Assert.Equal(compiled.Result.Error.Value, nodes.Result.Error.Value);
        }
        else
        {
            Assert.Equal(42, compiled.Result.Value);
            Assert.Equal(compiled.Result.Value, nodes.Result.Value);
        }

        async Task<(Result<int> Result, List<string> Calls)> Run(Plan<CompiledTranslation, int> form)
        {
            using var cancellation = new CancellationTokenSource();
            var probe = new ChoiceProbe(cancellation) { Selected = fail };
            var result = await StepRuntime.Default.RunAsync(
                form,
                new CompiledTranslation(probe),
                StepRuntime.Default.CreateContext(cancellationToken: cancellation.Token));
            return (result, probe.Calls);
        }
    }
}

internal sealed record UnmatchedChoiceError;

internal sealed record ChoiceZero(int Value);

internal sealed record ChoiceMapped(int Length);

internal sealed class SyncChoiceProbe(Action<int>? onEvent = null)
{
    public List<string> Events { get; } = [];

    public string Add(string kind, string name)
    {
        Events.Add($"{kind}:{name}");
        onEvent?.Invoke(Events.Count);
        return name;
    }
}

[Step]
internal sealed partial record SyncCompiledChoice(int Input, UnmatchedChoiceError Unmatched, SyncChoiceProbe Probe)
{
    private IStep<int> Execute() => Input == 3 ? Ok(30) : SyncChoiceSource(Probe, Probe.Add("create", "source"), Input, Unmatched)
        .OrElse(failure => failure switch
        {
            string error => error.Length == 1 ? (error == "1") switch
            {
                true => SyncChoiceResult(Probe, Probe.Add("create", "selected"), 10),
                false => SyncChoiceResult(Probe, Probe.Add("create", "route"), 0)
            } : Ok(40),
            _ => failure
        })
        .OrElse(failure =>
            failure switch
            {
                ChoiceZero error => SyncChoiceResult(Probe, Probe.Add("create", "outer"), error.Value + 20),
                _ => failure
            }
        );
}

internal static partial class ChoiceSteps
{
    [Step]
    internal sealed partial record SyncChoiceSource(
        SyncChoiceProbe Probe,
        string Name,
        int Input,
        UnmatchedChoiceError Unmatched)
    {
        private Result<int> Execute()
        {
            Probe.Add("run", Name);
            return Input == 0 ? Error(Unmatched) : Error(Input.ToString());
        }
    }

    [Step]
    internal sealed partial record SyncChoiceResult(SyncChoiceProbe Probe, string Name, int Value)
    {
        private Result<int> Execute()
        {
            Probe.Add("run", Name);
            return Value == 0 ? Error(new ChoiceZero(Value)) : Ok(Value);
        }
    }
}

[Step]
internal sealed partial record CompiledTerminalRecovery
{
    private IStep<int> Execute()
        => CompiledChoiceValue([], "source", 0)
            .Then<int, Result<Unit>>(_ => Error("missing"))
            .OrElse(failure =>
                failure switch
                {
                    string => Ok(),
                    _ => failure
                }
            )
            .Map(_ => 7);
}

internal sealed class ChoiceProbe(CancellationTokenSource cancellation)
{
    public List<string> Calls { get; } = [];
    public bool Selected { get; init; }
    public bool CancelInTest { get; init; }

    public bool Test()
    {
        Calls.Add("test");
        if (CancelInTest)
        {
            cancellation.Cancel();
        }
        return Selected;
    }

    public bool Source()
    {
        Calls.Add("source");
        cancellation.Cancel();
        return Selected;
    }

    public int Map(string value)
    {
        Calls.Add("map");
        return value.Length;
    }
}

[Step]
internal sealed partial record OrderedWhen(bool ActionFirst, bool Condition, List<string> Calls)
{
    private IStep<Unit> Execute()
        => ActionFirst
            ? When(action: new RecordWhenAction(Calls, Argument()), condition: Test())
            : When(Test(), new RecordWhenAction(Calls, Argument()));

    private bool Test()
    {
        Calls.Add("test");
        return Condition;
    }

    private int Argument()
    {
        Calls.Add("argument");
        return 1;
    }
}

[Step]
internal sealed partial record RecordWhenAction(List<string> Calls, int Value)
{
    private void Execute() => Calls.Add("run");
}

[Step]
internal sealed partial record CompiledWhen(ChoiceProbe Probe)
{
    private IStep<Unit> Execute() => When(Probe.Test(), new CompiledChoiceAction(Probe));
}

[Step]
internal sealed partial record CompiledChoiceAction(ChoiceProbe Probe)
{
    private async ValueTask Execute()
    {
        await Task.Yield();
        Probe.Calls.Add("action");
    }
}

[Step]
internal sealed partial record CompiledTranslation(ChoiceProbe Probe)
{
    private IStep<int> Execute()
        => new CompiledChoiceCancelledSource(Probe).MapError(failure =>
            failure switch
            {
                string error => new ChoiceMapped(Probe.Map(error)),
                _ => failure
            }
        );
}

[Step]
internal sealed partial record CompiledChoiceCancelledSource(ChoiceProbe Probe)
{
    private async ValueTask<Result<int>> Execute()
    {
        await Task.Yield();
        return Probe.Source() ? Error("missing") : Ok(42);
    }
}

[Step]
internal sealed partial record CompiledChoiceSource(int Input, UnmatchedChoiceError Unmatched, List<string> Calls)
{
    private IStep<int> Execute()
        => CompiledChoiceValue(Calls, "source", 0)
            .Then(
                IStep<int> (_) =>
                    Input == 0 ? new CompiledChoiceRejected(Unmatched) : new CompiledChoiceMissing(Input));
}

[Step]
internal sealed partial record CompiledChoice(int Input, UnmatchedChoiceError Unmatched, List<string> Calls)
{
    private IStep<int> Execute()
        => Input == 3
            ? Ok(30)
            : new CompiledChoiceSource(Input, Unmatched, Calls).OrElse(failure =>
                failure switch
                {
                    string error => error.Length == 1
                        ? error switch
                        {
                            "1" => CompiledChoiceValue(Calls, "selected", 10),
                            _ => CompiledChoiceValue(Calls, "default", 20)
                        }
                        : Ok(40),
                    _ => failure
                }
            );
}

[Step]
internal sealed partial record CompiledChoiceRejected(UnmatchedChoiceError Unmatched)
{
    private Result<int> Execute() => Error(Unmatched);
}

[Step]
internal sealed partial record CompiledChoiceMissing(int Input)
{
    private Result<int> Execute() => Error(Input.ToString());
}

internal static partial class ChoiceSteps
{
    [Step]
    internal sealed partial record CompiledChoiceValue(List<string> Calls, string Name, int Value)
    {
        private async ValueTask<int> Execute()
        {
            await Task.Yield();
            Calls.Add(Name);
            return Value;
        }
    }
}
