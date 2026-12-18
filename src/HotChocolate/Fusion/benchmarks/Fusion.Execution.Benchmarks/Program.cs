using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Running;
using HotChocolate.Fusion.Execution.Benchmarks;

var config = DefaultConfig.Instance
    .WithOption(ConfigOptions.DisableOptimizationsValidator, true);

if (args.Length > 0 && args[0] == "probe")
{
    CorpusPlanningProbe.Run(args);
}
else if (args.Length > 0 && args[0] == "store-probe")
{
    FetchResultStoreScenario.Probe(args.Length > 1 ? int.Parse(args[1]) : 3);
}
else if (args.Length == 0)
{
    BenchmarkRunner.Run<GraphQLQueryBenchmark>(config);
}
else
{
    BenchmarkSwitcher
        .FromAssembly(typeof(GraphQLQueryBenchmark).Assembly)
        .Run(args, config);
}
