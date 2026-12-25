using static Foam.Flow;

namespace Foam.Benchmarks.Orders;

[Step]
internal readonly partial record struct ChargeCard(Customer Customer, int Amount, OrderWaitMode Mode)
{
    private async ValueTask<Result<Payment>> Execute()
    {
        var (payment, error) = await ChargeAsync(Customer, Amount, Mode).ConfigureAwait(false);
        return error is null ? Ok(payment!) : Error(error);
    }

    internal static async ValueTask<(Payment? Payment, CardDeclined? Error)> ChargeAsync(
        Customer customer,
        int amount,
        OrderWaitMode mode)
    {
        if (mode == OrderWaitMode.Waiting)
        {
            await Task.Yield();
        }

        return amount <= customer.Limit
            ? (OrderData.Payment(customer, amount), null)
            : (null, new CardDeclined(customer.Id, amount));
    }
}
