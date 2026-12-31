using BenchmarkDotNet.Attributes;

namespace Foam.Benchmarks.Orders;

/// <summary>Compares native code, direct leaf calls, and the original and rewritten plans.</summary>
[MemoryDiagnoser]
public class PlaceOrderBenchmarks
{
    private PlaceOrder _request = null!;
    private Plan<PlaceOrder, Receipt> _rewritten = null!;
    private readonly StepContext _context = new();

    /// <summary>Whether the five asynchronous calls complete inline or yield in sequence.</summary>
    [Params(OrderWaitMode.Completed, OrderWaitMode.Waiting)]
    public OrderWaitMode WaitMode { get; set; }

    /// <summary>Checks that the workloads return the same receipt outside measurement.</summary>
    [GlobalSetup]
    public async Task SetupAsync()
    {
        _request = new PlaceOrder(7, 3, 5, WaitMode);
        var original = PlaceOrder.Plan;
        _rewritten =
            original.ReplaceAsync<OrderParts.FormatNumber, OrderParts.ReplacementFormatNumber, string>(static step =>
                new(step.Payment)
            );
        if (!original.Root.HasCompiledMethod || _rewritten.Root.HasCompiledMethod)
        {
            throw new InvalidOperationException("Only the original plan should have a compiled root.");
        }

        var expected = new Receipt("1013", "Ada", "Product", "Gift", 1006, 1013);
        await CheckAsync(Native, expected, nameof(Native)).ConfigureAwait(false);
        await CheckAsync(ByHand, expected, nameof(ByHand)).ConfigureAwait(false);
        await CheckAsync(Plan, expected, nameof(Plan)).ConfigureAwait(false);
        await CheckAsync(Rewritten, expected, nameof(Rewritten)).ConfigureAwait(false);
    }

    /// <summary>Runs the work as handwritten C# without steps or a plan.</summary>
    [Benchmark(Baseline = true)]
    public ValueTask<Result<Receipt>> Native()
        => NativeOrder.RunAsync(_request.CustomerId, _request.ProductId, _request.GiftId, _request.Mode);

    /// <summary>Calls the authored leaf methods directly, with cancellation checks.</summary>
    [Benchmark]
    public ValueTask<Result<Receipt>> ByHand() => OrderByHand.RunAsync(_request, _context);

    /// <summary>Runs the generated composition through Foam's normal entry point.</summary>
    [Benchmark]
    public ValueTask<Result<Receipt>> Plan() => _request.RunAsync(_context);

    /// <summary>Runs the plan with its number formatting step replaced.</summary>
    [Benchmark]
    public ValueTask<Result<Receipt>> Rewritten() => _context.Runtime.RunAsync(_rewritten, _request, _context);

    private async Task CheckAsync(Func<ValueTask<Result<Receipt>>> run, Receipt expected, string workload)
    {
        ValueTask<Result<Receipt>> pending;
        if (WaitMode == OrderWaitMode.Waiting)
        {
            // Hold the first Task.Yield continuation so a fast worker cannot race the suspension check.
            var context = new FirstYieldContext();
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                pending = run();
                if (pending.IsCompleted || context.Resume is null)
                {
                    throw new InvalidOperationException($"{workload} did not suspend on its first yield.");
                }
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }

            context.Resume();
        }
        else
        {
            pending = run();
            if (!pending.IsCompletedSuccessfully)
            {
                throw new InvalidOperationException($"{workload} did not complete inline.");
            }
        }

        var result = await pending.ConfigureAwait(false);
        if (!result.IsOk || result.Value != expected)
        {
            throw new InvalidOperationException($"{workload} did not return the expected receipt.");
        }
    }

    private sealed class FirstYieldContext : SynchronizationContext
    {
        public Action? Resume { get; private set; }

        public override void Post(SendOrPostCallback callback, object? state)
            => Resume = () => callback(state);
    }
}
