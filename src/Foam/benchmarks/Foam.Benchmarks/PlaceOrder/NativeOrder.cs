using System.Runtime.CompilerServices;
using static Foam.Flow;

namespace Foam.Benchmarks.Orders;

internal static class NativeOrder
{
    // Use the same result envelope and work, but no step records, context, or executor.
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static async ValueTask<Result<Receipt>> RunAsync(
        int customerId, int productId, int giftId, OrderWaitMode mode)
    {
        if (mode == OrderWaitMode.Waiting)
        {
            await Task.Yield();
        }

        var customer = OrderData.Customer(customerId);
        if (mode == OrderWaitMode.Waiting)
        {
            await Task.Yield();
        }

        var product = OrderData.Product(productId);
        if (product.Stock <= 0)
        {
            return Error(new OutOfStock(product.Id));
        }

        var line = OrderData.Line(product);
        var subtotal = OrderData.Subtotal(line);
        var loyalty = OrderData.Loyalty(customer);
        var season = OrderData.Season(subtotal);
        var discount = OrderData.Combine(loyalty, season);
        var price = OrderData.Tax(subtotal, discount);
        if (mode == OrderWaitMode.Waiting)
        {
            await Task.Yield();
        }

        var address = OrderData.Address(customer);
        if (mode == OrderWaitMode.Waiting)
        {
            await Task.Yield();
        }

        var gift = OrderData.Product(giftId);
        var shipping = OrderData.Shipping(address, gift);
        var total = price + shipping.Cost;
        if (mode == OrderWaitMode.Waiting)
        {
            await Task.Yield();
        }

        if (total > customer.Limit)
        {
            return Error(new CardDeclined(customer.Id, total));
        }

        var payment = OrderData.Payment(customer, total);
        var number = OrderData.Number(payment);
        return Ok(OrderData.Receipt(number, new OrderContext(customer, product), shipping, payment));
    }
}
