namespace Foam.Benchmarks.Orders;

[Step]
internal readonly partial record struct BuildReceipt(
    string Number, OrderContext Order, Shipping Shipping, Payment Payment)
{
    private Receipt Execute() => Create(Number, Order, Shipping, Payment);

    internal static Receipt Create(string number, OrderContext order, Shipping shipping, Payment payment)
        => OrderData.Receipt(number, order, shipping, payment);
}
