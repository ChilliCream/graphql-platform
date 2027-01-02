using System.Runtime.CompilerServices;
using static Foam.Flow;

namespace Foam.Benchmarks.Orders;

internal static class OrderByHand
{
    // Flatten the tree into one method, as in the prototype. Check cancellation before each leaf.
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static async ValueTask<Result<Receipt>> RunAsync(PlaceOrder request, StepContext context)
    {
        var cancellation = context.CancellationToken;
        cancellation.ThrowIfCancellationRequested();
        var customer = await OrderParts.GetCustomer.ReadAsync(request.CustomerId, request.Mode).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        var product = await OrderParts.GetProductById.ReadAsync(request.ProductId, request.Mode).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        if (OrderParts.CheckStock.Check(product) is { } stockError)
        {
            return Error(stockError);
        }

        cancellation.ThrowIfCancellationRequested();
        var line = OrderParts.CreateLine.Create(product);
        cancellation.ThrowIfCancellationRequested();
        var subtotal = OrderParts.CalculateSubtotal.Calculate(line);
        cancellation.ThrowIfCancellationRequested();
        var loyalty = OrderParts.LoyaltyDiscount.Calculate(customer);
        cancellation.ThrowIfCancellationRequested();
        var season = OrderParts.SeasonDiscount.Calculate(subtotal);
        cancellation.ThrowIfCancellationRequested();
        var discount = OrderParts.CombineDiscounts.Combine(loyalty, season);
        cancellation.ThrowIfCancellationRequested();
        var price = OrderParts.ApplyTax.Calculate(subtotal, discount);
        cancellation.ThrowIfCancellationRequested();
        var address = await OrderParts.GetAddress.ReadAsync(customer, request.Mode).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        var gift = await OrderParts.GetProductById.ReadAsync(request.GiftId, request.Mode).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        var shipping = OrderParts.CalculateShipping.Calculate(address, gift);
        var total = price + shipping.Cost;
        cancellation.ThrowIfCancellationRequested();
        var (payment, paymentError) = await OrderParts
            .ChargeCard.ChargeAsync(customer, total, request.Mode)
            .ConfigureAwait(false);
        if (paymentError is not null)
        {
            return Error(paymentError);
        }

        cancellation.ThrowIfCancellationRequested();
        var number = OrderParts.FormatNumber.Format(payment!);
        cancellation.ThrowIfCancellationRequested();
        return Ok(OrderParts.BuildReceipt.Create(number, new OrderContext(customer, product), shipping, payment!));
    }
}
