namespace Foam.AspNetCore.Tests;

[Step]
internal readonly partial record struct SaveProduct(Product Product)
{
    private Product Execute(RunCounter counter)
    {
        counter.Runs++;
        return Product;
    }
}
