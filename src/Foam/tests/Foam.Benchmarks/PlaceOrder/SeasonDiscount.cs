namespace Foam.Benchmarks.Orders;

[Step]
internal readonly partial record struct SeasonDiscount(int Subtotal)
{
    private int Execute() => Calculate(Subtotal);

    internal static int Calculate(int subtotal) => OrderData.Season(subtotal);
}
