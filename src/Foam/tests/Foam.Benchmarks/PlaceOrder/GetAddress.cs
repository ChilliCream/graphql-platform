namespace Foam.Benchmarks.Orders;

[Step]
internal readonly partial record struct GetAddress(Customer Customer, OrderWaitMode Mode)
{
    private ValueTask<Address> Execute() => ReadAsync(Customer, Mode);

    internal static async ValueTask<Address> ReadAsync(Customer customer, OrderWaitMode mode)
    {
        if (mode == OrderWaitMode.Waiting)
        {
            await Task.Yield();
        }

        return OrderData.Address(customer);
    }
}
