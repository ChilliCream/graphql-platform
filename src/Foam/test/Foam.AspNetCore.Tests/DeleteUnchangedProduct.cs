using static Foam.AspNetCore.Tests.Steps;

namespace Foam.AspNetCore.Tests;

[Step]
internal sealed partial record DeleteUnchangedProduct(int Id)
{
    private IStep<Unit> Execute()
        => from id in FindUnchangedProduct(Id)
           from deleted in DeleteProduct(id)
           select deleted;
}
