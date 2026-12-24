namespace Foam.Benchmarks.Orders;

[Step]
internal readonly partial record struct CalculateSubtotal(OrderLine Line)
{
    private int Execute() => Calculate(Line);

    internal static int Calculate(OrderLine line) => OrderData.Subtotal(line);
}
