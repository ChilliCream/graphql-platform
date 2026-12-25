using static Foam.Flow;

namespace Foam.Benchmarks.Orders;

[Step]
internal readonly partial record struct CheckStock(Product Product)
{
    private Result<Unit> Execute() => Check(Product) is { } error ? Error(error) : Ok();

    internal static OutOfStock? Check(Product product) => product.Stock > 0 ? null : new OutOfStock(product.Id);
}
