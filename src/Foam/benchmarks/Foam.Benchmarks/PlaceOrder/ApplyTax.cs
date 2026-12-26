namespace Foam.Benchmarks.Orders;

[Step]
internal readonly partial record struct ApplyTax(int Subtotal, int Discount)
{
    private int Execute() => Calculate(Subtotal, Discount);

    internal static int Calculate(int subtotal, int discount) => OrderData.Tax(subtotal, discount);
}
