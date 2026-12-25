namespace Foam.Benchmarks.Orders;

[Step]
internal readonly partial record struct GetCustomer(int Id, OrderWaitMode Mode)
{
    private ValueTask<Customer> Execute() => ReadAsync(Id, Mode);

    internal static async ValueTask<Customer> ReadAsync(int id, OrderWaitMode mode)
    {
        if (mode == OrderWaitMode.Waiting)
        {
            await Task.Yield();
        }

        return OrderData.Customer(id);
    }
}
