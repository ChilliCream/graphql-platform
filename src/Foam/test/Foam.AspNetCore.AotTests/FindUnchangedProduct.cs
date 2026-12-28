using static Foam.AspNetCore.AotTests.Steps;

namespace Foam.AspNetCore.AotTests;

[Step]
internal sealed partial record FindUnchangedProduct(int Id)
{
    private IStep<int> Execute()
        => from product in FindProduct(Id)
           from revision in CheckProductUnchanged(product.Id)
           select revision;
}
