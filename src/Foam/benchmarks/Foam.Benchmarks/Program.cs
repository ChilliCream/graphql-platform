using Foam.Benchmarks;
#if PLAN_STARTUP_AOT
return PlanStartupProbe.Run();
#else
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Toolchains;
using BenchmarkDotNet.Toolchains.CsProj;
using BenchmarkDotNet.Toolchains.DotNetCli;

if (args is ["--plan-startup-probe"])
{
    return PlanStartupProbe.Run();
}

if (args is ["--check-plan-startup-inventory"])
{
    return PlanStartupProbe.CheckInventory();
}

// BenchmarkDotNet 0.15.8's SDK lookup only knows runtime monikers through .NET 10.
// Use its out-of-process build and execution components with an explicit .NET 11 target.
var project = CsProjCoreToolchain.From(new NetCoreAppSettings("net11.0", null, ".NET 11"));
var toolchain = new Toolchain(project.Name, project.Generator, project.Builder, project.Executor);
var config = DefaultConfig.Instance
    .WithOptions(ConfigOptions.DisableParallelBuild)
    .AddJob(Job.Default.WithToolchain(toolchain).AsMutator());
var summaries = BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args, config);
return summaries.Any(summary => summary.HasCriticalValidationErrors || summary.Reports.Any(report => !report.Success))
    ? 1
    : 0;
#endif
