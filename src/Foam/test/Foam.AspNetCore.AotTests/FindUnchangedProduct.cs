namespace Foam.AspNetCore.AotTests;

internal static partial class Products
{
    [Step]
    internal sealed partial record FindUnchangedProduct(int Id)
    {
        private IStep<int> Execute()
            => from product in Products.FindProduct(Id)
               from revision in new CheckProductUnchanged(product.Id)
               select revision;
    }
}
