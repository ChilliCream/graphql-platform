namespace Foam.Benchmarks.Orders;

[Step]
internal sealed partial record LoadOrderContext(int CustomerId, int ProductId, OrderWaitMode Mode)
{
    private IStep<OrderContext> Execute()
        => from customer in Steps.GetCustomer(CustomerId, Mode)
           from product in Steps.GetProductById(ProductId, Mode)
           select new OrderContext(customer, product);
}
