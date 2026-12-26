namespace Foam.Benchmarks.Orders;

/// <summary>The order outcome for the benchmarks.</summary>
/// <param name="Number">The formatted payment identifier.</param>
/// <param name="Customer">The customer's name.</param>
/// <param name="Product">The purchased product's name.</param>
/// <param name="Gift">The gift product's name.</param>
/// <param name="Total">The amount paid.</param>
/// <param name="PaymentId">The payment identifier.</param>
public sealed record Receipt(string Number, string Customer, string Product, string Gift, int Total, int PaymentId);
