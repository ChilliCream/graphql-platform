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
        var customer = await GetCustomer.ReadAsync(request.CustomerId, request.Mode).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        var product = await GetProductById.ReadAsync(request.ProductId, request.Mode).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        if (CheckStock.Check(product) is { } stockError)
        {
            return Error(stockError);
        }

        cancellation.ThrowIfCancellationRequested();
        var line = CreateLine.Create(product);
        cancellation.ThrowIfCancellationRequested();
        var subtotal = CalculateSubtotal.Calculate(line);
        cancellation.ThrowIfCancellationRequested();
        var loyalty = LoyaltyDiscount.Calculate(customer);
        cancellation.ThrowIfCancellationRequested();
        var season = SeasonDiscount.Calculate(subtotal);
        cancellation.ThrowIfCancellationRequested();
        var discount = CombineDiscounts.Combine(loyalty, season);
        cancellation.ThrowIfCancellationRequested();
        var price = ApplyTax.Calculate(subtotal, discount);
        cancellation.ThrowIfCancellationRequested();
        var address = await GetAddress.ReadAsync(customer, request.Mode).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        var gift = await GetProductById.ReadAsync(request.GiftId, request.Mode).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        var shipping = CalculateShipping.Calculate(address, gift);
        var total = price + shipping.Cost;
        cancellation.ThrowIfCancellationRequested();
        var (payment, paymentError) = await ChargeCard.ChargeAsync(customer, total, request.Mode).ConfigureAwait(false);
        if (paymentError is not null)
        {
            return Error(paymentError);
        }

        cancellation.ThrowIfCancellationRequested();
        var number = FormatNumber.Format(payment!);
        cancellation.ThrowIfCancellationRequested();
        return Ok(BuildReceipt.Create(number, new OrderContext(customer, product), shipping, payment!));
    }
}
