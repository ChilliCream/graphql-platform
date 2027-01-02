namespace Foam.AspNetCore.Tests;

[Step]
internal sealed partial record DeleteUnchangedProduct(int Id)
{
    private IStep<Unit> Execute()
        => from id in new FindUnchangedProduct(Id)
           from deleted in new DeleteProduct(id)
           select deleted;
}
