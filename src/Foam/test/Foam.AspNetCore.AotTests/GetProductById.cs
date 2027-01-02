namespace Foam.AspNetCore.AotTests;

internal static partial class Products
{
    [Step]
    internal sealed partial record GetProductById(int Id)
    {
        private Product Execute() => new(Id, $"P{Id}");
    }
}
