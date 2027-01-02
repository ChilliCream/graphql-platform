namespace Foam.AspNetCore.Tests;

[Step]
internal sealed partial record FindUnchangedProduct(int Id)
{
    private IStep<int> Execute()
        => from product in new GetProductById(Id)
           from revision in new CheckProductUnchanged(product.Id)
           select revision;
}
