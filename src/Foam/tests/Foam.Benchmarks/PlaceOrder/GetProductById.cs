namespace Foam.Benchmarks.Orders;

[Step]
internal readonly partial record struct GetProductById(int Id, OrderWaitMode Mode)
{
    private ValueTask<Product> Execute() => ReadAsync(Id, Mode);

    internal static async ValueTask<Product> ReadAsync(int id, OrderWaitMode mode)
    {
        if (mode == OrderWaitMode.Waiting)
        {
            await Task.Yield();
        }

        return OrderData.Product(id);
    }
}
