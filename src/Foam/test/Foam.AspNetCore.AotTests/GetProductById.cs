namespace Foam.AspNetCore.AotTests;

[Step]
internal sealed partial record GetProductById(int Id)
{
    private Product Execute() => new(Id, $"P{Id}");
}
