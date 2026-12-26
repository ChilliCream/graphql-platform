namespace Foam.Benchmarks.Orders;

[Step]
internal readonly partial record struct CombineDiscounts(int Loyalty, int Season)
{
    private int Execute() => Combine(Loyalty, Season);

    internal static int Combine(int loyalty, int season) => OrderData.Combine(loyalty, season);
}
