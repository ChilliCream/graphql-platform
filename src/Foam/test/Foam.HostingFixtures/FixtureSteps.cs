using Microsoft.Extensions.DependencyInjection;

namespace Foam.HostingFixtures;

public interface IOrderBook;

[Step]
public sealed partial record PlaceOrder
{
    private int Execute(IOrderBook orders) => 1;
}

public interface IKeyStore;

[Step]
public sealed partial record AddKey
{
    private IStep<int> Execute() => Create();

    private static IStep<int> Create() => Flow.Step((IKeyStore store) => 1);
}

public static class FixtureServiceCollectionExtensions
{
    public static void AddFixtures(this IServiceCollection services) => services.AddFoam().ValidateOnStart();
}
