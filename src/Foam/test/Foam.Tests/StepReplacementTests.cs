using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Foam.Resilience;
using static Foam.Flow;
using static Foam.Resilience.Schedule;
using static Foam.Tests.StepReplacements.PriceStepsExtensions;

namespace Foam.Tests.StepReplacements;

// Generated steps. Each case runs in the compiled method and in the walk of the same plan.
public sealed class StepReplacementTests
{
    public static TheoryData<string, bool> Places
    {
        get
        {
            var data = new TheoryData<string, bool>();
            foreach (
                var place in new[]
                {
                    "chain",
                    "query",
                    "map error",
                    "recovery",
                    "using",
                    "finally",
                    "provide",
                    "when all",
                    "for each",
                    "parallel for each",
                    "validate",
                    "retry",
                    "timeout",
                    "timeout in retry",
                    "recursion",
                    "interface",
                    "async"
                })
            {
                data.Add(place, true);
                data.Add(place, false);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Places))]
    public async Task ExecuteAsync_Should_ReplaceTheStep_When_TheCompositionCallsIt(string place, bool compiled)
    {
        // arrange
        var replacement = PriceSteps.ReadPrice.Replace(static async (step, _) => step.Id + 1000);

        // act
        var original = await RunAsync(place, StepRuntime.Default, compiled);
        var replaced = await RunAsync(place, new StepRuntime(replacement), compiled);
        var limited = await RunAsync(place, new StepRuntime(LimitTo(place, replacement)), compiled);
        var elsewhere = await RunAsync(place, new StepRuntime(replacement.In<Unrelated>()), compiled);

        // assert
        var (expected, expectedReplaced) = (Expect(place, Read), Expect(place, static id => id + 1000));
        Assert.NotEqual(expected, expectedReplaced);
        Assert.Equal(
            (expected, expectedReplaced, expectedReplaced, expected),
            (original.Value, replaced.Value, limited.Value, elsewhere.Value));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(3, false)]
    public async Task ExecuteAsync_Should_CountInWrittenOrder_When_CallsOfAStepAreChained(int call, bool compiled)
    {
        // arrange
        var names = new List<string>();
        var replacement = PriceSteps.PassPrice.Replace(
            (step, _) =>
            {
                names.Add(step.Name);
                return new(0);
            });
        var runtime = new StepRuntime(replacement.In<PassPrices>(call));
        var plan = compiled ? PassPrices.Plan : PassPrices.Plan.RewriteWithoutCompiledMethods();

        // act
        var result = await runtime.RunAsync(plan, new PassPrices(), default);

        // assert
        Assert.True(result.IsOk);
        Assert.Equal([$"call {call}"], names);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_Should_ReplaceAStructStep_When_ACompositionCallsIt(bool compiled)
    {
        // arrange
        var runtime = new StepRuntime(PriceSteps.AddTax.Replace(static async (step, _) => step.Price * 2));

        // act
        var result = await RunAsync(ChainPrice.Plan, new ChainPrice(1), runtime, compiled);

        // assert
        Assert.Equal(20, result.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_Should_ReplaceAWholeComposition_When_ACompositionCallsIt(bool compiled)
    {
        // arrange
        var calls = new List<int>();
        var runtime = new StepRuntime(
            SumPrices.Replace(static async (step, _) => step.Id + 7),
            PriceSteps.ReadPrice.Replace(
                async (step, _) =>
                {
                    calls.Add(step.Id);
                    return 5;
                }));

        // act
        var result = await RunAsync(NestedPrice.Plan, new NestedPrice(1), runtime, compiled);

        // assert
        Assert.Equal(5, result.Value);
        Assert.Equal([8], calls);
    }

    [Theory]
    [InlineData(1, true, 1021)]
    [InlineData(1, false, 1021)]
    [InlineData(2, true, 1012)]
    [InlineData(2, false, 1012)]
    [InlineData(3, true, 30)]
    [InlineData(3, false, 30)]
    public async Task ExecuteAsync_Should_ReplaceOneCall_When_TheReplacementNamesItsNumber(
        int call,
        bool compiled,
        int expected)
    {
        // arrange
        var runtime = new StepRuntime(
            PriceSteps.ReadPrice.Replace(static async (step, _) => step.Id + 1000).In<SumPrices>(call));

        // act
        var result = await RunAsync(SumPrices.Plan, new SumPrices(1), runtime, compiled);

        // assert
        Assert.Equal(expected, result.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_Should_LimitTheReplacement_When_ANestedCompositionCallsTheSameStep(bool compiled)
    {
        // arrange
        var replacement = PriceSteps.ReadPrice.Replace(static async (step, _) => step.Id + 1000);

        // act
        var inner = await RunAsync(
            NestedPrice.Plan,
            new NestedPrice(1),
            new StepRuntime(replacement.In<SumPrices>(call: 2)),
            compiled);
        var outer = await RunAsync(
            NestedPrice.Plan,
            new NestedPrice(1),
            new StepRuntime(replacement.In<NestedPrice>()),
            compiled);

        // assert
        Assert.Equal(((10 + 1002) * 10, 30 + 1000), (inner.Value, outer.Value));
    }

    [Theory]
    [InlineData(1, true, true, 1001)]
    [InlineData(1, true, false, 1001)]
    [InlineData(1, false, true, 20)]
    [InlineData(1, false, false, 20)]
    [InlineData(2, true, true, 10)]
    [InlineData(2, true, false, 10)]
    [InlineData(2, false, true, 1002)]
    [InlineData(2, false, false, 1002)]
    public async Task ExecuteAsync_Should_CountEachBranch_When_BothCallTheStep(
        int call,
        bool first,
        bool compiled,
        int expected)
    {
        // arrange
        var runtime = new StepRuntime(
            PriceSteps.ReadPrice.Replace(static async (step, _) => step.Id + 1000).In<EitherPrice>(call));

        // act
        var result = await RunAsync(EitherPrice.Plan, new EitherPrice(first), runtime, compiled);

        // assert
        Assert.Equal(expected, result.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_Should_AwaitTheReplacement_When_EveryStepIsSynchronous(bool compiled)
    {
        // arrange
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = new StepRuntime(
            PriceSteps.ReadPrice.Replace(
                async (step, _) =>
                {
                    await resume.Task;
                    return step.Id + 1000;
                }));

        // act
        var pending = RunAsync(ChainPrice.Plan, new ChainPrice(1), runtime, compiled);
        var waits = !pending.IsCompleted;
        resume.SetResult();
        var result = await pending;

        // assert
        Assert.True(ChainPrice.Plan.Root.IsSynchronous);
        Assert.True(waits);
        Assert.Equal(1002, result.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_Should_StopTheComposition_When_TheReplacementFails(bool compiled)
    {
        // arrange
        var taxed = 0;
        var runtime = new StepRuntime(
            PriceSteps.ReadPrice.Replace(static async (step, _) => new MissingPrice(step.Id)),
            PriceSteps.AddTax.Replace(async (_, _) => ++taxed));

        // act
        var result = await RunAsync(ChainPrice.Plan, new ChainPrice(1), runtime, compiled);

        // assert
        Assert.Equal(new MissingPrice(1), result.Error.Value);
        Assert.Equal(0, taxed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_Should_Throw_When_TheReplacementThrows(bool compiled)
    {
        // arrange
        var fault = new IOException("replacement");
        var runtime = new StepRuntime(PriceSteps.ReadPrice.Replace((_, _) => throw fault));

        // act
        var error = await Assert.ThrowsAsync<IOException>(() =>
            RunAsync(ChainPrice.Plan, new ChainPrice(1), runtime, compiled).AsTask()
        );

        // assert
        Assert.Same(fault, error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_Should_NotRunTheReplacement_When_TheTokenIsCanceled(bool compiled)
    {
        // arrange
        using var source = new CancellationTokenSource();
        source.Cancel();
        var runs = 0;
        var runtime = new StepRuntime(PriceSteps.ReadPrice.Replace(async (_, _) => ++runs));
        var plan = compiled ? ChainPrice.Plan : ChainPrice.Plan.RewriteWithoutCompiledMethods();

        // act
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runtime.RunAsync(plan, new ChainPrice(1), runtime.CreateContext(cancellationToken: source.Token)).AsTask()
        );

        // assert
        Assert.Equal(source.Token, error.CancellationToken);
        Assert.Equal(0, runs);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_Should_Throw_When_TheReplacementReturnsNoOutcome(bool compiled)
    {
        // arrange
        var runtime = new StepRuntime(PriceSteps.ReadPrice.Replace(static (_, _) => default));

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunAsync(ChainPrice.Plan, new ChainPrice(1), runtime, compiled).AsTask()
        );

        // assert
        Assert.Equal("The replacement returned no outcome.", error.Message);
    }

    [Fact]
    public async Task ExecuteAsync_Should_RunTheGivenStep_When_AReplacementMatchesIt()
    {
        // arrange
        var executor = new StepExecutor(
            new StepRuntime(
                PriceSteps.ReadPrice.Replace(static async (_, _) => 1),
                ChainPrice.Replace(static async (_, _) => 100)));

        // act
        var step = await executor.ExecuteAsync<int>(ReadPrice(1), TestContext.Current.CancellationToken);
        var composition = await executor.ExecuteAsync<int>(new ChainPrice(1), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal((10, 2), (step.Value, composition.Value));
    }

    [Fact]
    public void Replace_Should_RejectNull()
    {
        // act
        var typed = Assert.Throws<ArgumentNullException>(() => PriceSteps.ReadPrice.Replace(null!));
        var composition = Assert.Throws<ArgumentNullException>(() => ChainPrice.Replace(null!));

        // assert
        Assert.Equal(("replacement", "replacement"), (typed.ParamName, composition.ParamName));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StackTrace_Should_BeTheSame_When_AnotherStepIsReplaced(bool compiled)
    {
        // arrange
        var replaced = new StepRuntime(PriceSteps.ReadPrice.Replace(static async (step, _) => step.Id + 1000));

        // act
        var original = await TraceAsync(StepRuntime.Default);
        var withReplacement = await TraceAsync(replaced);

        // assert
        Assert.Equal(original, withReplacement);
        Assert.Contains("ThrowPrice.Execute()", original[0], StringComparison.Ordinal);
        if (compiled)
        {
            Assert.Contains(
                $"FaultyPrice.RunAsync(StepContext context) in {AuthoredPath()}:line {FaultyPrice.ThrowLine}",
                string.Join('\n', original),
                StringComparison.Ordinal);
        }

        // The run is one call site, so both traces end in the same frame of this method.
        async Task<string[]> TraceAsync(StepRuntime runtime)
        {
            var error = await Assert.ThrowsAsync<IOException>(() =>
                RunAsync(FaultyPrice.Plan, new FaultyPrice(1), runtime, compiled).AsTask()
            );
            return error.StackTrace!.Split('\n', StringSplitOptions.TrimEntries);
        }
    }

    [Fact]
    public async Task StackTrace_Should_ShowTheCallInTheComposition_When_TheReplacementThrows()
    {
        // arrange
        var runtime = new StepRuntime(
            PriceSteps.ThrowPrice.Replace(static (_, _) => throw new IOException("replacement")));

        // act
        var original = await FrameAsync(StepRuntime.Default);
        var replaced = await FrameAsync(runtime);

        // assert
        Assert.Equal(original, replaced);

        static async Task<string> FrameAsync(StepRuntime runtime)
        {
            var error = await Assert.ThrowsAsync<IOException>(() =>
                RunAsync(FaultyPrice.Plan, new FaultyPrice(1), runtime, compiled: true).AsTask()
            );
            return Assert.Single(
                error.StackTrace!.Split('\n', StringSplitOptions.TrimEntries),
                static line => line.Contains("FaultyPrice.RunAsync(", StringComparison.Ordinal));
        }
    }

    private static string AuthoredPath([CallerFilePath] string path = "") => path;

    private static int Read(int id) => id * 10;

    private static ValueTask<Result<int>> RunAsync<TStep>(
        Plan<TStep, int> plan,
        TStep step,
        StepRuntime runtime,
        bool compiled)
        where TStep : IStep<int>
    {
        Assert.True(plan.Root.HasCompiledMethod);

        return runtime.RunAsync(
            compiled ? plan : plan.RewriteWithoutCompiledMethods(),
            step,
            runtime.CreateContext(cancellationToken: TestContext.Current.CancellationToken));
    }

    private static ValueTask<Result<int>> RunAsync(string place, StepRuntime runtime, bool compiled)
        => place switch
        {
            "chain" => RunAsync(ChainPrice.Plan, new ChainPrice(1), runtime, compiled),
            "query" => RunAsync(SumPrices.Plan, new SumPrices(1), runtime, compiled),
            "map error" => RunAsync(TranslatePrice.Plan, new TranslatePrice(1), runtime, compiled),
            "recovery" => RunAsync(RecoverPrice.Plan, new RecoverPrice(1), runtime, compiled),
            "using" => RunAsync(UsePrice.Plan, new UsePrice(1), runtime, compiled),
            "finally" => RunAsync(CleanPrice.Plan, new CleanPrice(1), runtime, compiled),
            "provide" => RunAsync(ScopedPrice.Plan, new ScopedPrice(1), runtime, compiled),
            "when all" => RunAsync(JoinPrices.Plan, new JoinPrices(1), runtime, compiled),
            "for each" => RunAsync(EachPrice.Plan, new EachPrice([1, 2]), runtime, compiled),
            "parallel for each" => RunAsync(ParallelPrice.Plan, new ParallelPrice([1, 2]), runtime, compiled),
            "validate" => RunAsync(ValidPrices.Plan, new ValidPrices(1), runtime, compiled),
            "retry" => RunAsync(RetriedPrice.Plan, new RetriedPrice(1), runtime, compiled),
            "timeout" => RunAsync(TimedPrice.Plan, new TimedPrice(1), runtime, compiled),
            "timeout in retry" => RunAsync(GuardedPrice.Plan, new GuardedPrice(1), runtime, compiled),
            "recursion" => RunAsync(CountedPrice.Plan, new CountedPrice(3), runtime, compiled),
            "interface" => RunAsync(PassedPrice.Plan, new PassedPrice(new PriceSteps.ReadPrice(1)), runtime, compiled),
            "async" => RunAsync(DelayedPrice.Plan, new DelayedPrice(1), runtime, compiled),
            _ => throw new ArgumentOutOfRangeException(nameof(place))
        };

    private static int Expect(string place, Func<int, int> read)
        => place switch
        {
            "chain" => read(1) + 1,
            "query" or "when all" or "for each" or "parallel for each" or "validate" => read(1) + read(2),
            "using" => read(read(1)),
            "recursion" => read(0) + 3,
            _ => read(1)
        };

    private static StepReplacement LimitTo(string place, StepReplacement replacement)
        => place switch
        {
            "chain" => replacement.In<ChainPrice>(),
            "query" => replacement.In<SumPrices>(),
            "map error" => replacement.In<TranslatePrice>(),
            "recovery" => replacement.In<RecoverPrice>(call: 1),
            "using" => replacement.In<UsePrice>(),
            "finally" => replacement.In<CleanPrice>(),
            "provide" => replacement.In<ScopedPrice>(),
            "when all" => replacement.In<JoinPrices>(),
            "for each" => replacement.In<EachPrice>(call: 1),
            "parallel for each" => replacement.In<ParallelPrice>(call: 1),
            "validate" => replacement.In<ValidPrices>(),
            "retry" => replacement.In<RetriedPrice>(call: 1),
            "timeout" => replacement.In<TimedPrice>(call: 1),
            "timeout in retry" => replacement.In<GuardedPrice>(call: 1),
            "recursion" => replacement.In<CountedPrice>(call: 1),
            "interface" => replacement.In<PassedPrice>(),
            "async" => replacement.In<DelayedPrice>(call: 1),
            _ => throw new ArgumentOutOfRangeException(nameof(place))
        };
}

internal sealed record MissingPrice(int Id);

internal sealed record TranslatedPrice(int Id);

internal static partial class PriceSteps
{
    [Step]
    internal sealed partial record ReadPrice(int Id)
    {
        private Result<int> Execute() => Id < 0 ? Error(new MissingPrice(Id)) : Ok(Id * 10);
    }

    [Step]
    internal sealed partial record MissPrice(int Id)
    {
        private Result<int> Execute() => Error(new MissingPrice(Id));
    }

    [Step]
    internal readonly partial record struct AddTax(int Price)
    {
        private int Execute() => Price + 1;
    }

    [Step]
    internal sealed partial record ReleasePrice(int Id)
    {
        private void Execute() => GC.KeepAlive(Id);
    }

    [Step]
    internal sealed partial record DelayPrice(int Id)
    {
        private async ValueTask<int> Execute(CancellationToken cancellationToken)
        {
            await Task.Delay(1, cancellationToken);
            return Id;
        }
    }

    [Step]
    internal sealed partial record ThrowPrice(int Price)
    {
        private int Execute() => throw new IOException($"price {Price > 0}");
    }

    [Step]
    internal sealed partial record PassPrice(IStep<int> Price, string Name)
    {
        private IStep<int> Execute() => Price;
    }
}

[Step]
internal sealed partial record PassPrices
{
    private IStep<int> Execute() => ReadPrice(1).PassPrice("call 1").PassPrice("call 2").PassPrice("call 3");
}

[Step]
internal sealed partial record Unrelated(int Id)
{
    private IStep<int> Execute() => ReadPrice(Id);
}

[Step]
internal sealed partial record ChainPrice(int Id)
{
    private IStep<int> Execute() => ReadPrice(Id).Then(price => AddTax(price));
}

[Step]
internal sealed partial record SumPrices(int Id)
{
    private IStep<int> Execute() => from first in ReadPrice(Id) from second in ReadPrice(Id + 1) select first + second;
}

[Step]
internal sealed partial record NestedPrice(int Id)
{
    private IStep<int> Execute() => new SumPrices(Id).Then(sum => ReadPrice(sum));
}

[Step]
internal sealed partial record EitherPrice(bool First)
{
    private IStep<int> Execute() => First ? ReadPrice(1) : ReadPrice(2);
}

[Step]
internal sealed partial record TranslatePrice(int Id)
{
    private IStep<int> Execute()
        => ReadPrice(Id)
            .MapError(error =>
                error switch
                {
                    MissingPrice missing => new TranslatedPrice(missing.Id)
                }
            );
}

[Step]
internal sealed partial record RecoverPrice(int Id)
{
    private IStep<int> Execute() => MissPrice(Id).OrElse(_ => ReadPrice(Id));
}

[Step]
internal sealed partial record UsePrice(int Id)
{
    private IStep<int> Execute() => Using(ReadPrice(Id), price => ReadPrice(price), price => ReleasePrice(price));
}

[Step]
internal sealed partial record CleanPrice(int Id)
{
    private IStep<int> Execute() => ReadPrice(Id).Finally(ReleasePrice(Id));
}

[Step]
internal sealed partial record ScopedPrice(int Id)
{
    private IStep<int> Execute() => Provide(ReadPrice(Id), "scope");
}

[Step]
internal sealed partial record JoinPrices(int Id)
{
    private IStep<int> Execute() => WhenAll(ReadPrice(Id), ReadPrice(Id + 1)).Map((first, second) => first + second);
}

[Step]
internal sealed partial record EachPrice(ImmutableArray<int> Ids)
{
    private IStep<int> Execute() => ForEach(Ids, id => ReadPrice(id)).Map(prices => prices.Sum());
}

[Step]
internal sealed partial record ParallelPrice(ImmutableArray<int> Ids)
{
    private IStep<int> Execute()
        => ParallelForEach(Ids, id => DelayPrice(id).Then(delayed => ReadPrice(delayed))).Map(prices => prices.Sum());
}

[Step]
internal sealed partial record ValidPrices(int Id)
{
    private IStep<int> Execute() => Validate(ReadPrice(Id), ReadPrice(Id + 1)).Map((first, second) => first + second);
}

[Step]
internal sealed partial record RetriedPrice(int Id)
{
    private IStep<int> Execute() => ReadPrice(Id).Retry(On<MissingPrice>(Recurs(1)));
}

[Step]
internal sealed partial record TimedPrice(int Id)
{
    private IStep<int> Execute() => ReadPrice(Id).Timeout(TimeSpan.FromMinutes(1));
}

[Step]
internal sealed partial record GuardedPrice(int Id)
{
    private IStep<int> Execute() => ReadPrice(Id).Timeout(TimeSpan.FromMinutes(1)).Retry(On<MissingPrice>(Recurs(1)));
}

[Step]
internal sealed partial record CountedPrice(int Remaining)
{
    private IStep<int> Execute()
        => Remaining == 0 ? ReadPrice(Remaining) : new CountedPrice(Remaining - 1).Map(price => price + 1);
}

[Step]
internal sealed partial record PassedPrice(IStep<int> Source)
{
    private IStep<int> Execute() => Source.Map(price => price);
}

[Step]
internal sealed partial record DelayedPrice(int Id)
{
    private IStep<int> Execute() => DelayPrice(Id).Then(id => ReadPrice(id));
}

[Step]
internal sealed partial record FaultyPrice(int Id)
{
    internal const int ThrowLine = 667;

    private IStep<int> Execute() => ReadPrice(Id).Then(price => ThrowPrice(price));
}
