namespace Foam.Benchmarks.Orders;

[Step]
internal sealed partial record PriceOrder(OrderContext Order)
{
    private IStep<int> Execute()
        => from line in Steps.CreateLine(Order.Product)
           from subtotal in Steps.CalculateSubtotal(line)
           from discount in Steps.CalculateDiscount(Order.Customer, subtotal)
           from total in Steps.ApplyTax(subtotal, discount)
           select total;
}
