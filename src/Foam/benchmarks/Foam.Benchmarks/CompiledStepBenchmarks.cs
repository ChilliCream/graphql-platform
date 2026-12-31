using System.Runtime.CompilerServices;
using BenchmarkDotNet.Attributes;

namespace Foam.Benchmarks;

/// <summary>
/// Compares the generated composition entry, its leaf call shape, and direct execution.
/// </summary>
[MemoryDiagnoser]
public class CompiledStepBenchmarks
{
    private readonly StepContext _context = new();
    private readonly IncrementThree _three = new(17);
    private readonly IncrementTen _ten = new(17);
    private readonly IncrementTenAsync _tenAsync = new(17);
    private CancellationTokenSource _source = null!;
    private StepContext _liveContext;

    /// <summary>Checks that every workload uses compiled code where expected and returns the same value.</summary>
    [GlobalSetup]
    public void Setup()
    {
        _source = new CancellationTokenSource();
        _liveContext = StepRuntime.Default.CreateContext(cancellationToken: _source.Token);

        if (!IncrementThree.Plan.Root.HasCompiledMethod || !IncrementTen.Plan.Root.HasCompiledMethod
            || !IncrementTenAsync.Plan.Root.HasCompiledMethod)
        {
            throw new InvalidOperationException("Expected an attached compiled method for each composition.");
        }

        Check(Sync3Generated(), 20, nameof(Sync3Generated));
        Check(Sync3EmittedShape(), 20, nameof(Sync3EmittedShape));
        Check(Sync3Execute(), 20, nameof(Sync3Execute));
        Check(Sync10Generated(), 27, nameof(Sync10Generated));
        Check(Sync10EmittedShape(), 27, nameof(Sync10EmittedShape));
        Check(Sync10Execute(), 27, nameof(Sync10Execute));
        Check(Sync10LiveGenerated(), 27, nameof(Sync10LiveGenerated));
        Check(Sync10LiveEmittedShape(), 27, nameof(Sync10LiveEmittedShape));
        Check(Sync10LiveExecute(), 27, nameof(Sync10LiveExecute));
        Check(Async10Generated(), 27, nameof(Async10Generated));
        Check(Async10EmittedShape(), 27, nameof(Async10EmittedShape));
        Check(Async10Execute(), 27, nameof(Async10Execute));
    }

    /// <summary>Disposes the live token source after measurement.</summary>
    [GlobalCleanup]
    public void Cleanup() => _source.Dispose();

    /// <summary>Runs the generated composition entry.</summary>
    [Benchmark]
    [BenchmarkCategory("Sync3")]
    public ValueTask<Result<int>> Sync3Generated() => _three.RunAsync(_context);

    /// <summary>Handwrites the generated composition's leaf calls.</summary>
    [Benchmark]
    [BenchmarkCategory("Sync3")]
    public ValueTask<Result<int>> Sync3EmittedShape() => _three.HandwrittenEmittedShape(_context);

    /// <summary>Calls leaf Execute directly with one cancellation check per step.</summary>
    [Benchmark]
    [BenchmarkCategory("Sync3")]
    public Result<int> Sync3Execute() => _three.HandwrittenExecute(_context);

    /// <summary>Runs the generated composition entry.</summary>
    [Benchmark]
    [BenchmarkCategory("Sync10")]
    public ValueTask<Result<int>> Sync10Generated() => _ten.RunAsync(_context);

    /// <summary>Handwrites the generated composition's leaf calls.</summary>
    [Benchmark]
    [BenchmarkCategory("Sync10")]
    public ValueTask<Result<int>> Sync10EmittedShape() => _ten.HandwrittenEmittedShape(_context);

    /// <summary>Calls leaf Execute directly with one cancellation check per step.</summary>
    [Benchmark]
    [BenchmarkCategory("Sync10")]
    public Result<int> Sync10Execute() => _ten.HandwrittenExecute(_context);

    /// <summary>Runs the generated composition entry.</summary>
    [Benchmark]
    [BenchmarkCategory("Sync10Live")]
    public ValueTask<Result<int>> Sync10LiveGenerated() => _ten.RunAsync(_liveContext);

    /// <summary>Handwrites the generated composition's leaf calls.</summary>
    [Benchmark]
    [BenchmarkCategory("Sync10Live")]
    public ValueTask<Result<int>> Sync10LiveEmittedShape() => _ten.HandwrittenEmittedShape(_liveContext);

    /// <summary>Calls leaf Execute directly with one cancellation check per step.</summary>
    [Benchmark]
    [BenchmarkCategory("Sync10Live")]
    public Result<int> Sync10LiveExecute() => _ten.HandwrittenExecute(_liveContext);

    /// <summary>Runs the generated composition entry.</summary>
    [Benchmark]
    [BenchmarkCategory("Async10")]
    public ValueTask<Result<int>> Async10Generated() => _tenAsync.RunAsync(_context);

    /// <summary>Handwrites the generated composition's leaf calls.</summary>
    [Benchmark]
    [BenchmarkCategory("Async10")]
    public ValueTask<Result<int>> Async10EmittedShape() => _tenAsync.HandwrittenEmittedShape(_context);

    /// <summary>Calls leaf Execute directly with one cancellation check per step.</summary>
    [Benchmark]
    [BenchmarkCategory("Async10")]
    public ValueTask<Result<int>> Async10Execute() => _tenAsync.HandwrittenExecute(_context);

    private static void Check(ValueTask<Result<int>> pending, int expected, string workload)
    {
        if (!pending.IsCompletedSuccessfully)
        {
            throw new InvalidOperationException($"{workload} did not complete inline successfully.");
        }

        Check(pending.GetAwaiter().GetResult(), expected, workload);
    }

    private static void Check(Result<int> result, int expected, string workload)
    {
        if (!result.IsOk || result.Value != expected)
        {
            throw new InvalidOperationException($"{workload} did not return {expected}.");
        }
    }
}

// Mirror the emitted check, call and unwrap order; spell out the generated factory bodies.
// The first leaf is constructed separately in the emitted path and has its own admission check.
internal readonly partial record struct IncrementThree
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal async ValueTask<Result<int>> HandwrittenEmittedShape(StepContext context)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var first = new Calculations.PlainIncrement(Value);
        context.CancellationToken.ThrowIfCancellationRequested();
        var result1 = await first.RunAsync(context).ConfigureAwait(false);
        var value1 = result1.Value;
        context.CancellationToken.ThrowIfCancellationRequested();
        var result2 = await new Calculations.PlainIncrement(value1).RunAsync(context).ConfigureAwait(false);
        var value2 = result2.Value;
        context.CancellationToken.ThrowIfCancellationRequested();
        var result3 = await new Calculations.PlainIncrement(value2).RunAsync(context).ConfigureAwait(false);
        var value3 = result3.Value;
        return Flow.Ok(value3);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal Result<int> HandwrittenExecute(StepContext context)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var value1 = Calculations.PlainIncrement.Increment(Value);
        context.CancellationToken.ThrowIfCancellationRequested();
        var value2 = Calculations.PlainIncrement.Increment(value1);
        context.CancellationToken.ThrowIfCancellationRequested();
        var value3 = Calculations.PlainIncrement.Increment(value2);
        return Flow.Ok(value3);
    }
}

internal readonly partial record struct IncrementTen
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal async ValueTask<Result<int>> HandwrittenEmittedShape(StepContext context)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var first = new Calculations.PlainIncrement(Value);
        context.CancellationToken.ThrowIfCancellationRequested();
        var result1 = await first.RunAsync(context).ConfigureAwait(false);
        var value1 = result1.Value;
        context.CancellationToken.ThrowIfCancellationRequested();
        var result2 = await new Calculations.PlainIncrement(value1).RunAsync(context).ConfigureAwait(false);
        var value2 = result2.Value;
        context.CancellationToken.ThrowIfCancellationRequested();
        var result3 = await new Calculations.PlainIncrement(value2).RunAsync(context).ConfigureAwait(false);
        var value3 = result3.Value;
        context.CancellationToken.ThrowIfCancellationRequested();
        var result4 = await new Calculations.PlainIncrement(value3).RunAsync(context).ConfigureAwait(false);
        var value4 = result4.Value;
        context.CancellationToken.ThrowIfCancellationRequested();
        var result5 = await new Calculations.PlainIncrement(value4).RunAsync(context).ConfigureAwait(false);
        var value5 = result5.Value;
        context.CancellationToken.ThrowIfCancellationRequested();
        var result6 = await new Calculations.PlainIncrement(value5).RunAsync(context).ConfigureAwait(false);
        var value6 = result6.Value;
        context.CancellationToken.ThrowIfCancellationRequested();
        var result7 = await new Calculations.PlainIncrement(value6).RunAsync(context).ConfigureAwait(false);
        var value7 = result7.Value;
        context.CancellationToken.ThrowIfCancellationRequested();
        var result8 = await new Calculations.PlainIncrement(value7).RunAsync(context).ConfigureAwait(false);
        var value8 = result8.Value;
        context.CancellationToken.ThrowIfCancellationRequested();
        var result9 = await new Calculations.PlainIncrement(value8).RunAsync(context).ConfigureAwait(false);
        var value9 = result9.Value;
        context.CancellationToken.ThrowIfCancellationRequested();
        var result10 = await new Calculations.PlainIncrement(value9).RunAsync(context).ConfigureAwait(false);
        var value10 = result10.Value;
        return Flow.Ok(value10);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal Result<int> HandwrittenExecute(StepContext context)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var value1 = Calculations.PlainIncrement.Increment(Value);
        context.CancellationToken.ThrowIfCancellationRequested();
        var value2 = Calculations.PlainIncrement.Increment(value1);
        context.CancellationToken.ThrowIfCancellationRequested();
        var value3 = Calculations.PlainIncrement.Increment(value2);
        context.CancellationToken.ThrowIfCancellationRequested();
        var value4 = Calculations.PlainIncrement.Increment(value3);
        context.CancellationToken.ThrowIfCancellationRequested();
        var value5 = Calculations.PlainIncrement.Increment(value4);
        context.CancellationToken.ThrowIfCancellationRequested();
        var value6 = Calculations.PlainIncrement.Increment(value5);
        context.CancellationToken.ThrowIfCancellationRequested();
        var value7 = Calculations.PlainIncrement.Increment(value6);
        context.CancellationToken.ThrowIfCancellationRequested();
        var value8 = Calculations.PlainIncrement.Increment(value7);
        context.CancellationToken.ThrowIfCancellationRequested();
        var value9 = Calculations.PlainIncrement.Increment(value8);
        context.CancellationToken.ThrowIfCancellationRequested();
        var value10 = Calculations.PlainIncrement.Increment(value9);
        return Flow.Ok(value10);
    }
}

internal readonly partial record struct IncrementTenAsync
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal async ValueTask<Result<int>> HandwrittenEmittedShape(StepContext context)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var first = Calculations.PlainIncrementAsync(Value);
        context.CancellationToken.ThrowIfCancellationRequested();
        var result1 = await context
            .CallAsync<int, Calculations.PlainIncrementAsync>(first, typeof(IncrementTenAsync), 1)
            .ConfigureAwait(false);
        var value1 = result1.Value;
        context.CancellationToken.ThrowIfCancellationRequested();
        var result2 = await context
            .CallAsync<int, Calculations.PlainIncrementAsync>(
                Calculations.PlainIncrementAsync(value1),
                typeof(IncrementTenAsync),
                2)
            .ConfigureAwait(false);
        var value2 = result2.Value;
        context.CancellationToken.ThrowIfCancellationRequested();
        var result3 = await context
            .CallAsync<int, Calculations.PlainIncrementAsync>(
                Calculations.PlainIncrementAsync(value2),
                typeof(IncrementTenAsync),
                3)
            .ConfigureAwait(false);
        var value3 = result3.Value;
        context.CancellationToken.ThrowIfCancellationRequested();
        var result4 = await context
            .CallAsync<int, Calculations.PlainIncrementAsync>(
                Calculations.PlainIncrementAsync(value3),
                typeof(IncrementTenAsync),
                4)
            .ConfigureAwait(false);
        var value4 = result4.Value;
        context.CancellationToken.ThrowIfCancellationRequested();
        var result5 = await context
            .CallAsync<int, Calculations.PlainIncrementAsync>(
                Calculations.PlainIncrementAsync(value4),
                typeof(IncrementTenAsync),
                5)
            .ConfigureAwait(false);
        var value5 = result5.Value;
        context.CancellationToken.ThrowIfCancellationRequested();
        var result6 = await context
            .CallAsync<int, Calculations.PlainIncrementAsync>(
                Calculations.PlainIncrementAsync(value5),
                typeof(IncrementTenAsync),
                6)
            .ConfigureAwait(false);
        var value6 = result6.Value;
        context.CancellationToken.ThrowIfCancellationRequested();
        var result7 = await context
            .CallAsync<int, Calculations.PlainIncrementAsync>(
                Calculations.PlainIncrementAsync(value6),
                typeof(IncrementTenAsync),
                7)
            .ConfigureAwait(false);
        var value7 = result7.Value;
        context.CancellationToken.ThrowIfCancellationRequested();
        var result8 = await context
            .CallAsync<int, Calculations.PlainIncrementAsync>(
                Calculations.PlainIncrementAsync(value7),
                typeof(IncrementTenAsync),
                8)
            .ConfigureAwait(false);
        var value8 = result8.Value;
        context.CancellationToken.ThrowIfCancellationRequested();
        var result9 = await context
            .CallAsync<int, Calculations.PlainIncrementAsync>(
                Calculations.PlainIncrementAsync(value8),
                typeof(IncrementTenAsync),
                9)
            .ConfigureAwait(false);
        var value9 = result9.Value;
        context.CancellationToken.ThrowIfCancellationRequested();
        var result10 = await context
            .CallAsync<int, Calculations.PlainIncrementAsync>(
                Calculations.PlainIncrementAsync(value9),
                typeof(IncrementTenAsync),
                10)
            .ConfigureAwait(false);
        var value10 = result10.Value;
        return Flow.Ok(value10);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal async ValueTask<Result<int>> HandwrittenExecute(StepContext context)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var value1 = await Calculations.PlainIncrementAsync.Increment(Value).ConfigureAwait(false);
        context.CancellationToken.ThrowIfCancellationRequested();
        var value2 = await Calculations.PlainIncrementAsync.Increment(value1).ConfigureAwait(false);
        context.CancellationToken.ThrowIfCancellationRequested();
        var value3 = await Calculations.PlainIncrementAsync.Increment(value2).ConfigureAwait(false);
        context.CancellationToken.ThrowIfCancellationRequested();
        var value4 = await Calculations.PlainIncrementAsync.Increment(value3).ConfigureAwait(false);
        context.CancellationToken.ThrowIfCancellationRequested();
        var value5 = await Calculations.PlainIncrementAsync.Increment(value4).ConfigureAwait(false);
        context.CancellationToken.ThrowIfCancellationRequested();
        var value6 = await Calculations.PlainIncrementAsync.Increment(value5).ConfigureAwait(false);
        context.CancellationToken.ThrowIfCancellationRequested();
        var value7 = await Calculations.PlainIncrementAsync.Increment(value6).ConfigureAwait(false);
        context.CancellationToken.ThrowIfCancellationRequested();
        var value8 = await Calculations.PlainIncrementAsync.Increment(value7).ConfigureAwait(false);
        context.CancellationToken.ThrowIfCancellationRequested();
        var value9 = await Calculations.PlainIncrementAsync.Increment(value8).ConfigureAwait(false);
        context.CancellationToken.ThrowIfCancellationRequested();
        var value10 = await Calculations.PlainIncrementAsync.Increment(value9).ConfigureAwait(false);
        return Flow.Ok(value10);
    }
}
