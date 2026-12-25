namespace Foam.Benchmarks.Orders;

[Step]
internal sealed partial record PrepareShipping(Customer Customer, int GiftId, OrderWaitMode Mode)
{
    private IStep<Shipping> Execute()
        => from address in Steps.GetAddress(Customer, Mode)
           from gift in Steps.GetProductById(GiftId, Mode)
           from shipping in Steps.CalculateShipping(address, gift)
           select shipping;
}
