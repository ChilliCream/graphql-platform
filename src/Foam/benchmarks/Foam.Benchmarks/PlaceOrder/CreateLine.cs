namespace Foam.Benchmarks.Orders;

[Step]
internal readonly partial record struct CreateLine(Product Product)
{
    private OrderLine Execute() => Create(Product);

    internal static OrderLine Create(Product product) => OrderData.Line(product);
}
