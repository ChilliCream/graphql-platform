namespace Foam.AspNetCore.AotTests;

[Step]
internal sealed partial record FindUnchangedProduct(int Id)
{
    private IStep<int> Execute()
        => from product in new FindProduct(Id)
           from revision in new CheckProductUnchanged(product.Id)
           select revision;
}
