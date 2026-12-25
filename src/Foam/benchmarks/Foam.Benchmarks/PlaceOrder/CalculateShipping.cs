namespace Foam.Benchmarks.Orders;

[Step]
internal readonly partial record struct CalculateShipping(Address Address, Product Gift)
{
    private Shipping Execute() => Calculate(Address, Gift);

    internal static Shipping Calculate(Address address, Product gift) => OrderData.Shipping(address, gift);
}
