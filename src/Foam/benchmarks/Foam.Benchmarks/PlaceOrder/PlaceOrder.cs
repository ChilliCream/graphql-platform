namespace Foam.Benchmarks.Orders;

[Step]
internal sealed partial record PlaceOrder(int CustomerId, int ProductId, int GiftId, OrderWaitMode Mode)
{
    private IStep<Receipt> Execute()
        => from order in OrderParts.LoadOrderContext(CustomerId, ProductId, Mode)
           where OrderParts.CheckStock(order.Product)
           from price in OrderParts.PriceOrder(order)
           from shipping in OrderParts.PrepareShipping(order.Customer, GiftId, Mode)
           from payment in OrderParts.ChargeCard(order.Customer, price + shipping.Cost, Mode)
           from receipt in OrderParts.CreateReceipt(order, shipping, payment)
           select receipt;
}
