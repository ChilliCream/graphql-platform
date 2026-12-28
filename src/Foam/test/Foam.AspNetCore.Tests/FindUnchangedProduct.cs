using static Foam.AspNetCore.Tests.Steps;

namespace Foam.AspNetCore.Tests;

[Step]
internal sealed partial record FindUnchangedProduct(int Id)
{
    private IStep<int> Execute()
        => from product in GetProductById(Id)
           from revision in CheckProductUnchanged(product.Id)
           select revision;
}
