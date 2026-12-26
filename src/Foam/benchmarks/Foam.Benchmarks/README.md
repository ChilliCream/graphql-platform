# Foam benchmarks

From `src/Foam/`, list or run the benchmarks with the repository SDK:

```sh
dotnet run -c Release --project benchmarks/Foam.Benchmarks -- --list flat
dotnet run -c Release --project benchmarks/Foam.Benchmarks -- \
  --job Short --iterationTime 230 --filter '*ExecutionBenchmarks.*'
dotnet run -c Release --project benchmarks/Foam.Benchmarks -- \
  --job Dry --iterationCount 3 --warmupCount 1 --filter '*CompilerBenchmarks.*'
```

All cases report managed bytes allocated per operation. The execution cases check outcomes, real suspension, and cleanup before measurement. The compiler cases generate from parsed sources at 20,000 step declarations, either with a fresh driver or after a private leaf contract edit. The `WithStepList` cases add an `IServiceCollection` reference, a service on most `Result` leaves and compositions that call a closed generic leaf, so that the generator also writes the step list of the startup check. See [Measure Foam](../../../../docs/foam/benchmarks.md) for the workloads and numbers.

## Plan construction and first use

```sh
dotnet run -c Release --project benchmarks/Foam.Benchmarks -- --filter '*PlanStartupBenchmarks*'
```

The three cases time the public `Plan` constructor on fresh trees of 3, 29, and 1,001 nodes. Tree construction is outside the timed region. Before it is timed, each iteration builds a batch of independent roots to avoid reusing cached node analysis on older runtimes. The medium and large trees have bound reads; the small one does not. Results are per plan, not per batch.

For generated plans, measure the first access to every `Plan` holder in a new process instead:

```sh
dotnet build benchmarks/Foam.Benchmarks -c Release -m:4 --artifacts-path "$out/jit"
managed="$out/jit/bin/Foam.Benchmarks/release/Foam.Benchmarks.dll"
dotnet "$managed" --check-plan-startup-inventory
dotnet "$managed" --plan-startup-probe

dotnet publish benchmarks/Foam.Benchmarks -c Release -r linux-x64 -m:4 \
  -p:PlanStartupProbe=true --artifacts-path "$out/aot"
"$out/aot/publish/Foam.Benchmarks/release_linux-x64/Foam.Benchmarks"
```

Set `out` to an absolute output directory. The Native AOT publish selects only the probe entry point, not BenchmarkDotNet. It uses a separate restore from the managed benchmark build.

Run the managed inventory check after adding or removing a generated plan. It compares the direct getter list used by both executables against the assembly metadata. The timed probe does not use reflection or execute steps. Its first pass reports elapsed time, current-thread managed allocations, and current-thread JIT compilation time. The JIT measurement includes the probe's getter delegates, which are first invoked inside the measured interval. The second pass rereads the cached holders as a control. The reported node count sums distinct structural nodes per holder without following call links, so a callee is counted under its own holder.

For a revision comparison, use identical probe sources on both revisions, check both inventories, then interleave 20 fresh processes for each revision and runtime, alternating the order. Record the one-minute machine load; treat timing samples above 2 as inconclusive. These numbers cover holder initialization, not process launch, compilation of source, or step execution.
