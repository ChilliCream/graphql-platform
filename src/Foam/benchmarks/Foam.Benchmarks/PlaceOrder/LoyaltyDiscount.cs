namespace Foam.Benchmarks.Orders;

[Step]
internal readonly partial record struct LoyaltyDiscount(Customer Customer)
{
    private int Execute() => Calculate(Customer);

    internal static int Calculate(Customer customer) => OrderData.Loyalty(customer);
}
