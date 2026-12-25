namespace Foam.Benchmarks.Orders;

[Step]
internal sealed partial record PlaceOrder(int CustomerId, int ProductId, int GiftId, OrderWaitMode Mode)
{
    private IStep<Receipt> Execute()
        => from order in Steps.LoadOrderContext(CustomerId, ProductId, Mode)
           where Steps.CheckStock(order.Product)
           from price in Steps.PriceOrder(order)
           from shipping in Steps.PrepareShipping(order.Customer, GiftId, Mode)
           from payment in Steps.ChargeCard(order.Customer, price + shipping.Cost, Mode)
           from receipt in Steps.CreateReceipt(order, shipping, payment)
           select receipt;
}
