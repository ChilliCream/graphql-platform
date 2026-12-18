using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Toolchains.InProcess.Emit;
using HotChocolate.Fusion.Execution.Results;

namespace HotChocolate.Fusion.Execution.Benchmarks;

/// <summary>
/// Merges the source schema responses of a planned operation into a
/// <see cref="FetchResultStore"/> and finalizes the result, for successful and failed shapes.
/// Each operation is one request: every fetch merged into a fresh store, then finalized.
/// </summary>
[MemoryDiagnoser]
[Config(typeof(InProcessConfig))]
public class FetchResultStoreMergeBenchmark
{
    private const int SmallStoreCount = 512;
    private const int LargeStoreCount = 32;

    private FetchResultStoreScenario _scenario = null!;

    [ParamsAllValues]
    public FetchResultStoreCase Case { get; set; }

    [GlobalSetup(Targets = [nameof(MergeAndFinalize_N1), nameof(Finalize_N1)])]
    public void SetupSmall()
        => _scenario = FetchResultStoreScenario.Create(Case, entityCount: 1, SmallStoreCount);

    [GlobalSetup(Targets = [nameof(MergeAndFinalize_N100), nameof(Finalize_N100)])]
    public void SetupLarge()
        => _scenario = FetchResultStoreScenario.Create(Case, entityCount: 100, LargeStoreCount);

    [IterationSetup(Targets = [nameof(MergeAndFinalize_N1), nameof(MergeAndFinalize_N100)])]
    public void PrepareMerge() => _scenario.Prepare(merge: false);

    [IterationSetup(Targets = [nameof(Finalize_N1), nameof(Finalize_N100)])]
    public void PrepareFinalize() => _scenario.Prepare(merge: true);

    [IterationCleanup]
    public void CleanupIteration() => _scenario.Clean();

    [GlobalCleanup]
    public void Cleanup() => _scenario.Dispose();

    [Benchmark(OperationsPerInvoke = SmallStoreCount)]
    public int MergeAndFinalize_N1() => _scenario.MergeAndFinalize();

    [Benchmark(OperationsPerInvoke = LargeStoreCount)]
    public int MergeAndFinalize_N100() => _scenario.MergeAndFinalize();

    [Benchmark(OperationsPerInvoke = SmallStoreCount)]
    public int Finalize_N1() => _scenario.Finalize();

    [Benchmark(OperationsPerInvoke = LargeStoreCount)]
    public int Finalize_N100() => _scenario.Finalize();

    // BenchmarkDotNet cannot build for the benchmark target framework yet, so every run
    // shares the host process.
    internal sealed class InProcessConfig : ManualConfig
    {
        public InProcessConfig()
            => AddJob(
                Job.Default
                    .WithToolchain(InProcessEmitToolchain.Instance)
                    .WithLaunchCount(3)
                    .WithWarmupCount(10)
                    .WithIterationCount(20)
                    .WithInvocationCount(1)
                    .WithUnrollFactor(1));
    }
}
