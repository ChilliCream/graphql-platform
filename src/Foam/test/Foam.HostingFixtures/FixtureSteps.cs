using Microsoft.Extensions.DependencyInjection;

namespace Foam.HostingFixtures;

public interface IOrderBook;

[Step]
public sealed partial record PlaceOrder
{
    private int Execute(IOrderBook orders) => 1;
}

public static class FixtureServiceCollectionExtensions
{
    public static void AddFixtures(this IServiceCollection services) => services.AddFoam().ValidateOnStart();
}
