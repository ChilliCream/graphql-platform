using System.Diagnostics;
using System.Runtime;
using System.Runtime.CompilerServices;

namespace Foam.Benchmarks;

internal static class PlanStartupProbe
{
    public static int Run()
    {
        var entries = CreateEntries();
        var coldRoots = new PlanNode[entries.Length];
        var cachedRoots = new PlanNode[entries.Length];

        // Warm the harness without reading a generated holder.
        _ = Measure([], []);
        var cold = Measure(entries, coldRoots);
        var cached = Measure(entries, cachedRoots);
        if (!coldRoots.AsSpan().SequenceEqual(cachedRoots))
        {
            throw new InvalidOperationException("Generated plans did not keep the same roots on the second read.");
        }

        var counter = new NodeCounter();
        var nodes = coldRoots.Sum(counter.Count);
        var mode = RuntimeFeature.IsDynamicCodeSupported ? "jit" : "aot";
        Console.WriteLine(
            FormattableString.Invariant(
                $"startup|{mode}|plans={entries.Length}|nodes={nodes}|ms={cold.ElapsedMs:F6}|bytes={cold.Bytes}|jit_ms={cold.JitMs:F6}|cached_ms={cached.ElapsedMs:F6}|cached_bytes={cached.Bytes}"));
        return 0;
    }

#if !PLAN_STARTUP_AOT
    public static int CheckInventory()
    {
        var discovered = typeof(PlanStartupProbe)
            .Assembly.GetTypes()
            .Where(type =>
                type.GetProperties(
                        System.Reflection.BindingFlags.Public
                            | System.Reflection.BindingFlags.Static
                            | System.Reflection.BindingFlags.DeclaredOnly)
                    .Any(property =>
                        property.Name == "Plan"
                        && property.PropertyType.IsGenericType
                        && property.PropertyType.GetGenericTypeDefinition() == typeof(Plan<,>)
                    )
            )
            .ToHashSet();
        var entries = CreateEntries();
        var registered = entries.Select(entry => entry.Owner).ToHashSet();
        if (entries.Length != registered.Count || !discovered.SetEquals(registered))
        {
            Console.Error.WriteLine($"Missing plans: {string.Join(", ", discovered.Except(registered))}");
            Console.Error.WriteLine($"Extra plans: {string.Join(", ", registered.Except(discovered))}");
            Console.Error.WriteLine($"Duplicate entries: {entries.Length - registered.Count}");
            return 1;
        }

        Console.WriteLine($"Verified inventory: {entries.Length} generated plans.");
        return 0;
    }
#endif

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Measurement Measure(PlanEntry[] entries, PlanNode[] roots)
    {
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        var jit = JitInfo.GetCompilationTime(currentThread: true);
        var start = Stopwatch.GetTimestamp();
        for (var i = 0; i < entries.Length; i++)
        {
            roots[i] = entries[i].GetRoot();
        }

        var elapsed = Stopwatch.GetElapsedTime(start);
        return new(
            elapsed.TotalMilliseconds,
            GC.GetAllocatedBytesForCurrentThread() - bytes,
            (JitInfo.GetCompilationTime(currentThread: true) - jit).TotalMilliseconds);
    }

    private readonly record struct Measurement(double ElapsedMs, long Bytes, double JitMs);

    private readonly record struct PlanEntry(Type Owner, Func<PlanNode> GetRoot);

    private sealed class NodeCounter : PlanVisitor
    {
        private readonly HashSet<PlanNode> _seen = [with(ReferenceEqualityComparer.Instance)];

        public int Count(PlanNode root)
        {
            _seen.Clear();
            VisitAndConvert(root);
            return _seen.Count;
        }

        public override PlanNode Visit(PlanNode node) => _seen.Add(node) ? base.Visit(node) : node;

        // A shared callee counts under its own holder, never once per call site.
        protected override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node) => node;
    }

    private static PlanEntry Entry<TRoot, TResult>(Func<Plan<TRoot, TResult>> getPlan)
        where TRoot : IStep<TResult>
        => new(typeof(TRoot), () => getPlan().Root);

    // Static calls root precisely these holders under Native AOT. The managed audit detects drift.
    private static PlanEntry[] CreateEntries()
        => [
            Entry(static () => Calculations.AddAmount.Plan),
            Entry(static () => BaseTotal.Plan),
            Entry(static () => CalculateMixedTotal.Plan),
            Entry(static () => CalculateTotal.Plan),
            Entry(static () => IncrementTen.Plan),
            Entry(static () => IncrementTenAsync.Plan),
            Entry(static () => IncrementThree.Plan),
            Entry(static () => IntermediateTotal.Plan),
            Entry(static () => Calculations.MultiplyAmount.Plan),
            Entry(static () => NestedTotal.Plan),
            Entry(static () => Orders.OrderParts.ApplyTax.Plan),
            Entry(static () => Orders.OrderParts.BuildReceipt.Plan),
            Entry(static () => Orders.OrderParts.CalculateDiscount.Plan),
            Entry(static () => Orders.OrderParts.CalculateShipping.Plan),
            Entry(static () => Orders.OrderParts.CalculateSubtotal.Plan),
            Entry(static () => Orders.OrderParts.ChargeCard.Plan),
            Entry(static () => Orders.OrderParts.CheckStock.Plan),
            Entry(static () => Orders.OrderParts.CombineDiscounts.Plan),
            Entry(static () => Orders.OrderParts.CreateLine.Plan),
            Entry(static () => Orders.OrderParts.CreateReceipt.Plan),
            Entry(static () => Orders.OrderParts.FormatNumber.Plan),
            Entry(static () => Orders.OrderParts.GetAddress.Plan),
            Entry(static () => Orders.OrderParts.GetCustomer.Plan),
            Entry(static () => Orders.OrderParts.GetProductById.Plan),
            Entry(static () => Orders.OrderParts.LoadOrderContext.Plan),
            Entry(static () => Orders.OrderParts.LoyaltyDiscount.Plan),
            Entry(static () => Orders.PlaceOrder.Plan),
            Entry(static () => Orders.OrderParts.PrepareShipping.Plan),
            Entry(static () => Orders.OrderParts.PriceOrder.Plan),
            Entry(static () => Orders.OrderParts.ReplacementFormatNumber.Plan),
            Entry(static () => Orders.OrderParts.SeasonDiscount.Plan),
            Entry(static () => Calculations.PlainIncrement.Plan),
            Entry(static () => Calculations.PlainIncrementAsync.Plan),
            Entry(static () => RecoverAmount.Plan),
            Entry(static () => RejectAmount.Plan),
            Entry(static () => Calculations.ReleaseAmount.Plan),
            Entry(static () => Calculations.RequireAmount.Plan),
            Entry(static () => Calculations.ScaleAmountAfterSignal.Plan),
            Entry(static () => Calculations.UnexpectedContinuation.Plan),
            Entry(static () => UseAmount.Plan)
        ];
}
