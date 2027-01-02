using BenchmarkDotNet.Attributes;

namespace Foam.Benchmarks;

[MemoryDiagnoser]
public class PlanStartupBenchmarks
{
    private const int BatchSize = 32;
    private readonly PlanNode<Calculations.PlainIncrement, int>[] _roots = new PlanNode<
        Calculations.PlainIncrement,
        int
    >[BatchSize];
    private readonly Plan<Calculations.PlainIncrement, int>[] _plans = new Plan<Calculations.PlainIncrement, int>[
        BatchSize
    ];

    // Fresh roots prevent older runtimes' per-node caches from hiding validation cost.
    [IterationSetup(Target = nameof(Small))]
    public void SetupSmall()
    {
        for (var i = 0; i < BatchSize; i++)
        {
            var constant = PlanNode.Ok<Calculations.PlainIncrement, int>(0);
            _roots[i] = PlanNode.Ok(PlanNode.Ok(constant));
        }
    }

    [IterationSetup(Target = nameof(Medium))]
    public void SetupMedium() => FillChain(7);

    [IterationSetup(Target = nameof(Large))]
    public void SetupLarge() => FillChain(250);

    [Benchmark(OperationsPerInvoke = BatchSize)]
    public void Small() => ConstructPlans();

    [Benchmark(OperationsPerInvoke = BatchSize)]
    public void Medium() => ConstructPlans();

    [Benchmark(OperationsPerInvoke = BatchSize)]
    public void Large() => ConstructPlans();

    private void ConstructPlans()
    {
        for (var i = 0; i < BatchSize; i++)
        {
            _plans[i] = new(_roots[i]);
        }
    }

    private void FillChain(int length)
    {
        for (var i = 0; i < BatchSize; i++)
        {
            PlanNode<Calculations.PlainIncrement, int> root = PlanNode.Ok<Calculations.PlainIncrement, int>(0);
            for (var j = 0; j < length; j++)
            {
                var value = PlanNode.Parameter<int>("value");
                var read =
                    PlanNode.Ok<Calculations.PlainIncrement, int>(
                        (ref _, scope) => scope.Get(value),
                        parametersRead: [value]);
                root = PlanNode.Then(root, PlanNode.Lambda(value, read));
            }

            _roots[i] = root;
        }
    }
}
