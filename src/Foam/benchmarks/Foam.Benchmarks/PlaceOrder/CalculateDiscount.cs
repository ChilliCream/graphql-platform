namespace Foam.Benchmarks.Orders;

[Step]
internal sealed partial record CalculateDiscount(Customer Customer, int Subtotal)
{
    private IStep<int> Execute()
        => from loyalty in Steps.LoyaltyDiscount(Customer)
           from season in Steps.SeasonDiscount(Subtotal)
           from discount in Steps.CombineDiscounts(loyalty, season)
           select discount;
}
