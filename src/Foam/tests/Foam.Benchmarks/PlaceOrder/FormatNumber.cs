namespace Foam.Benchmarks.Orders;

[Step]
internal readonly partial record struct FormatNumber(Payment Payment)
{
    private string Execute() => Format(Payment);

    internal static string Format(Payment payment) => OrderData.Number(payment);
}
