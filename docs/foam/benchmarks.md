# Measure Foam

[BenchmarkDotNet](../../src/Foam/benchmarks/Foam.Benchmarks) measures six execution paths through generated typed plans and two generator operations at 20,000 step declarations. All eight cases report elapsed time and managed bytes allocated per operation.

## Run the benchmarks

From `src/Foam/`, use the SDK selected by the repository:

```sh
dotnet run -c Release --project benchmarks/Foam.Benchmarks -- --list flat

dotnet run -c Release --project benchmarks/Foam.Benchmarks -- \
  --job Short --iterationTime 230 --filter '*ExecutionBenchmarks.*'

dotnet run -c Release --project benchmarks/Foam.Benchmarks -- \
  --job Dry --iterationCount 3 --warmupCount 1 --filter '*CompilerBenchmarks.*'
```

BenchmarkDotNet writes Markdown, CSV and HTML reports. For comparisons, use the same SDK, job settings, workload and machine, with other work stopped. An async entry can complete synchronously; use the mixed case to measure suspension.

Foam's .NET 11 projects enable runtime async. To get the full performance benefit in your app, add `<Features>$(Features);runtime-async=on</Features>` to a `<PropertyGroup>` in its `.csproj`, because that project compiles your steps and Foam's generated methods. The package does not enable the setting for you.

> **Provisional measurements (2026-12-15).** Other builds were running on this machine. Re-measure on a quiet machine before using these numbers as a baseline.

> **Measured before the single asynchronous entry.** All execution numbers on this page, including the cutover table, were measured when synchronous steps and compositions still had their own synchronous path. Every step now runs through one `ValueTask` entry, so expect today's execution to be slower. It has not been measured again.

The table below was measured with compiler state machines, before the benchmark project enabled runtime async.

These runs used BenchmarkDotNet 0.15.8, .NET SDK 11.0.100, .NET 11.0.1, and a Ryzen 9 9950X on Linux x64.

<a id="current-execution-measurements"></a>

## Executing typed plans

[ExecutionBenchmarks](../../src/Foam/benchmarks/Foam.Benchmarks/ExecutionBenchmarks.cs) measures warmed plans. The execution job used one process launch, three warmups and three measured iterations per case, with a target iteration time of 230 ms.

| Case               | Workload                                                              |        Mean | Allocated/op |
| ------------------ | --------------------------------------------------------------------- | ----------: | -----------: |
| `SynchronousChain` | Three synchronous struct leaves: add, add, multiply                   |   143.00 ns |          0 B |
| `MixedChainAsync`  | Two synchronous leaves between two suspending calls                   | 1,252.20 ns |      1,624 B |
| `Recover`          | Match one error and run a fallback step (before whole-error `OrElse`) |    74.81 ns |          0 B |
| `UsingCleanup`     | Acquire an integer resource, use it, then release it                  |   102.03 ns |          0 B |
| `FailingPath`      | Propagate a typed failure without entering the next step              |    60.40 ns |          0 B |
| `NestedStepCall`   | Traverse three linked compositions with four arithmetic leaves        |   210.53 ns |          0 B |

The mixed case resumes reusable signals inline, after each asynchronous call has registered its continuation. It measures suspension and resumption without a scheduler handoff. The failing and recovery cases reuse the error instance, so they do not measure error construction. The historical recovery figures do not measure the current whole-error `OrElse` switch.

### Synchronous plan measurements at cutover

These BenchmarkDotNet measurements are from the typed-plan cutover, the change on 2026-12-15 that made every step run through its generated plan nodes. They report warmed execution on Linux x64, Ryzen 9 9950X, .NET 11.0.1 (SDK 11.0.100), BenchmarkDotNet 0.15.8. No concurrent job was known to be running in the measurement lane; other lanes were not checked.

| Workload                                                   |     Mean | Managed bytes/op |
| ---------------------------------------------------------- | -------: | ---------------: |
| `Do`                                                       | 32.35 ns |                0 |
| `Finally`                                                  | 32.21 ns |                0 |
| Three-value query                                          | 59.00 ns |                0 |
| `Recover` matching one error (before whole-error `OrElse`) | 37.21 ns |                0 |
| `Using` with successful body and release                   | 42.68 ns |                0 |
| Three synchronous struct leaves                            | 65.43 ns |                0 |
| Three linked compositions                                  | 91.80 ns |                0 |

The figures measure those specific prebuilt plans, not initial plan construction, suspended execution, or calls that allocate a record class or an error.

There was an unexplained slowdown from the node spike to cutover. The arithmetic chain and linked compositions measured 29.38 ns and 50.83 ns in the spike, then 65.43 ns and 91.80 ns at cutover. In the current suite they measured 143.00 ns and 210.53 ns, both at 0 B/op. These are not matched timing runs: the current suite uses generated entry points and runs with different job settings under load. The numbers do not isolate the cause or establish another regression.

## Measuring the generator

<a id="current-generator-measurements"></a>

[CompilerBenchmarks](../../src/Foam/benchmarks/Foam.Benchmarks/CompilerBenchmarks.cs) uses the same 20,000-declaration project for both cases: 1,000 files containing 20 step declarations each, plus an unrelated source file. Each case used one process launch and three single-operation measurements under BenchmarkDotNet's cold-start strategy. The timed code calls Roslyn's `RunGeneratorsAndUpdateCompilation`; parsing input, full compiler diagnostics, usage analysis and assembly emission are not part of that measurement.

| Case         | Workload                                                     |       Mean |    Allocated/op |
| ------------ | ------------------------------------------------------------ | ---------: | --------------: |
| `ColdBuild`  | Fresh generator driver and parsed compilation                | 4,286.8 ms | 1,276,253,696 B |
| `SingleEdit` | One leaf contract change, replayed from the same warm driver |   714.4 ms |    36,064,920 B |

The compiler timings varied widely: 2,853–6,954 ms for cold generation and 328–1,368 ms for the single edit.

Use the [scale runner](../../src/Foam/test/Foam.ScaleTests) for additional edit shapes and to verify that the edited compilation generates the same files as a fresh driver.

```sh
dotnet run -c Release --project test/Foam.ScaleTests -- 20000 --callers --signature
dotnet run -c Release --project test/Foam.ScaleTests -- 1000 --callers --track
```

The scale runner times `RunGeneratorsAndUpdateCompilation` separately from diagnostics, usage analysis, and emission. `--emit` adds checks and assembly emission on the cold generated compilation. Use `--track` to inspect which stages reran, not for comparable timings: Roslyn's bookkeeping adds work. See [incremental work](architecture.md#incremental-work) for how to read the counts.

Scale runner flags for computed values and edits:

- `--computed` adds two computed values to one composition in five, mixing integer, tuple, helper and terminal nullable projections in queries and fluent calls.
- `--computed-nullable[=let|map|map-nonnull|select]` implies `--computed`. It swaps in intermediate nullable `let`, `Map` before `Then`, and `select` before `Then`. Use `=let`, `=map` or `=select` to swap in just that shape and leave the rest of the rotation unchanged. Use `=map-nonnull` for a non-null reference control at the same positions as `=map`: it projects `Label(x) ?? ""` and reads `s.Length` in the next step. For a generator from before 2026-12-18, which lost the nullable annotations of computed values, measure generation without `--compile`, `--emit`, `--verify` or cache `--track`: the generated code reports CS8603 during compilation.
- `--cache-comparison` measures cold generation and independent one-file edits from the same warm driver. Add `--verify` to compile the results and compare edited generator output with fresh runs. Its `CompositionBody` edit still targets the first computed shape, an integer `Map`, not an intermediate nullable value.

The sections below summarize historical generator measurements from an earlier version of the generator.

### One caller or many

An implementation edit preserves the leaf's error types. The private and shared edits change the type returned by `Error`. A private leaf feeds one root; a shared leaf feeds every root. With `--reusable-caller`, the private leaf feeds the root through a reusable composition.

At 1,000 declarations, a private edit changed one binding, one analysis and one generated file. A shared edit changed all 100 root bindings and analyses and all 50 generated files.

```sh
dotnet run -c Release --project test/Foam.ScaleTests -- 1000 --callers --reusable-caller --track
```

### Repeated edits

In one historical 2,000-edit run, a single driver carried changes to leaf conditions across 1,000 files. The first 100 edits averaged 22.7 ms and the last 100 averaged 41.9 ms. All generated files matched a fresh driver.

## The startup check

`ValidateOnStart()` keeps every listed leaf in a trimmed or Native AOT application, also one that nothing else uses. An application that calls only `AddFoam()` does not pay for the check.

Size of a linux-x64 Native AOT executable with 500 `record` leaves and 500 compositions:

| Application                                     |     Bytes |                                            Change |
| ----------------------------------------------- | --------: | ------------------------------------------------: |
| `AddFoam()` alone, before the step list existed | 5,560,448 |                                                   |
| `AddFoam()` alone                               | 5,560,448 |                                                 0 |
| `AddFoam().ValidateOnStart()`                   | 6,062,160 | +501,712 (+9.0%), about 1,000 bytes for each leaf |

The start-up time of the check is not published yet. The compositions of this workload call only steps of their own project, so the check reads the list of leaves and walks no plan.
