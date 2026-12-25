namespace Foam.Benchmarks.Orders;

[Step]
internal sealed partial record CreateReceipt(OrderContext Order, Shipping Shipping, Payment Payment)
{
    private IStep<Receipt> Execute()
        => from number in Steps.FormatNumber(Payment)
           from receipt in Steps.BuildReceipt(number, Order, Shipping, Payment)
           select receipt;
}
