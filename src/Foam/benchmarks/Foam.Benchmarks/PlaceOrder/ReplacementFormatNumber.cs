namespace Foam.Benchmarks.Orders;

[Step]
internal readonly partial record struct ReplacementFormatNumber(Payment Payment)
{
    private string Execute() => OrderData.Number(Payment);
}
